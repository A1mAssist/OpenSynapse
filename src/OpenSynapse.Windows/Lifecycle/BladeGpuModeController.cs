using System.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Displays;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.Windows.Lifecycle;

internal readonly record struct BladeGpuModeState(
    BladeGpuModeSnapshot Snapshot,
    DedicatedGpuModeStatus Dedicated,
    WindowsDisplayTopologySnapshot Topology)
{
    internal BladeGpuModeBlockReason BlockReason(BladeGpuMode target)
    {
        if (!BladeGpuModes.IsAvailable(Snapshot, target))
            return BladeGpuModeResultMapper.GetBlockedReason(Snapshot, Dedicated, target);
        if (target == BladeGpuMode.Auto)
        {
            var reason = BlockReason(BladeGpuMode.Integrated);
            return reason != BladeGpuModeBlockReason.None ? reason : BlockReason(BladeGpuMode.Standard);
        }

        var releaseMux = Snapshot.MuxPresent && Snapshot.Mux.Mode == BladeDisplayMuxMode.Discrete &&
            target != BladeGpuMode.Discrete;
        if (!releaseMux && BladeGpuModes.GetCurrentMode(Snapshot) == target) return BladeGpuModeBlockReason.None;
        if (!Topology.IsKnown) return BladeGpuModeBlockReason.DisplayTopology;
        if (!Topology.HasActiveInternalDisplay) return BladeGpuModeBlockReason.InternalDisplayUnavailable;

        var writeMux = releaseMux || (target == BladeGpuMode.Discrete && Snapshot.Mux.Mode != BladeDisplayMuxMode.Discrete);
        // Re-enabling a stopped adapter does not require the panel's route name to be readable yet.
        if (!writeMux && target != BladeGpuMode.Integrated) return BladeGpuModeBlockReason.None;
        if (!Topology.InternalDisplayRouteKnown) return BladeGpuModeBlockReason.DisplayTopology;
        if (writeMux) return Snapshot.Mux.CanChange ? BladeGpuModeBlockReason.None : BladeGpuModeBlockReason.NoMux;
        if (Topology.HasExternalDisplay) return BladeGpuModeBlockReason.ExternalDisplay;
        if (WindowsDisplayTopology.IsDiscreteAdapter(Topology.InternalAdapterName))
            return BladeGpuModeBlockReason.InternalDisplayUnsupported;
        return BladeGpuModeBlockReason.None;
    }
}

/// <summary>
/// The only place that executes a GPU mode change. It owns the ordering between the
/// PnP adapter switch and the firmware MUX, checks the display topology after each
/// destructive step, and restores the previous route when a display disappears.
/// </summary>
internal sealed class BladeGpuModeController
{
    private static readonly TimeSpan DefaultPostCheckTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(400);

    private readonly Func<CancellationToken, ValueTask<BladeDisplayMuxStatus>> _readMux;
    private readonly Func<BladeDisplayMuxMode, CancellationToken, ValueTask<BladeDisplayMuxSwitchResult>> _setMux;
    private readonly Func<DedicatedGpuModeStatus> _getDedicatedStatus;
    private readonly Func<bool, CancellationToken, Task<DedicatedGpuSwitchResult>> _setDedicatedEnabled;
    private readonly Func<bool, CancellationToken, Task<DedicatedGpuSwitchResult?>> _trySetDedicatedEnabledSilently;
    private readonly Func<CancellationToken, Task<DedicatedGpuSwitchResult>> _restartDedicated;
    private readonly Func<CancellationToken, Task<DedicatedGpuSwitchResult>> _recoverDedicated;
    private readonly Func<DedicatedGpuModeStatus> _getRecoveryStatus;
    private readonly Func<WindowsDisplayTopologySnapshot> _readTopology;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _postCheckTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly GpuModeRecoveryMarkerStore _recoveryMarker;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly DisplayCaptureLifecycle _capture;
    private bool _capturePaused;
    private bool _operationUncertain;

    internal BladeGpuModeController(
        Func<CancellationToken, ValueTask<BladeDisplayMuxStatus>> readMux,
        Func<BladeDisplayMuxMode, CancellationToken, ValueTask<BladeDisplayMuxSwitchResult>> setMux,
        Func<DedicatedGpuModeStatus> getDedicatedStatus,
        Func<bool, CancellationToken, Task<DedicatedGpuSwitchResult>> setDedicatedEnabled,
        Func<bool, CancellationToken, Task<DedicatedGpuSwitchResult?>> trySetDedicatedEnabledSilently,
        Func<CancellationToken, Task<DedicatedGpuSwitchResult>> restartDedicated,
        Func<WindowsDisplayTopologySnapshot> readTopology,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeSpan? postCheckTimeout = null,
        TimeSpan? pollInterval = null,
        string? recoveryMarkerPath = null, Func<uint?>? readBootId = null,
        Func<CancellationToken, Task<DedicatedGpuSwitchResult>>? recoverDedicated = null,
        Func<DedicatedGpuModeStatus>? getRecoveryStatus = null,
        DisplayCaptureLifecycle? capture = null)
    {
        _capture = capture ?? new DisplayCaptureLifecycle();
        _recoveryMarker = new GpuModeRecoveryMarkerStore(recoveryMarkerPath, readBootId);
        _operationUncertain = _recoveryMarker.Exists && !_recoveryMarker.CanRecoverAfterRestart();
        ArgumentNullException.ThrowIfNull(setDedicatedEnabled);
        ArgumentNullException.ThrowIfNull(trySetDedicatedEnabledSilently);
        ArgumentNullException.ThrowIfNull(restartDedicated);
        _readMux = readMux ?? throw new ArgumentNullException(nameof(readMux));
        _setMux = setMux ?? throw new ArgumentNullException(nameof(setMux));
        _getDedicatedStatus = getDedicatedStatus ?? throw new ArgumentNullException(nameof(getDedicatedStatus));
        _setDedicatedEnabled = (enabled, token) => TrackWriteAsync(() => setDedicatedEnabled(enabled, token));
        _trySetDedicatedEnabledSilently = (enabled, token) => TrackWriteAsync(() => trySetDedicatedEnabledSilently(enabled, token));
        _restartDedicated = token => TrackWriteAsync(() => restartDedicated(token));
        _recoverDedicated = token => TrackWriteAsync(() => (recoverDedicated ?? restartDedicated)(token));
        _getRecoveryStatus = getRecoveryStatus ?? getDedicatedStatus;
        _readTopology = readTopology ?? throw new ArgumentNullException(nameof(readTopology));
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
        _postCheckTimeout = postCheckTimeout ?? DefaultPostCheckTimeout;
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    internal ValueTask<BladeGpuModeState> ReadStateAsync(
        ushort productId,
        CancellationToken cancellationToken = default) =>
        // Adapter/topology enumeration and a completed MUX read can all run synchronously.
        new(Task.Run(() => ReadStateCoreAsync(productId, cancellationToken), cancellationToken));

    private async Task<BladeGpuModeState> ReadStateCoreAsync(
        ushort productId,
        CancellationToken cancellationToken)
    {
        var dedicated = _getDedicatedStatus();
        BladeDisplayMuxStatus mux;
        try
        {
            mux = await _readMux(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            mux = default;
        }

        return new BladeGpuModeState(
            BuildSnapshot(productId, dedicated, mux),
            dedicated,
            _readTopology());
    }

    internal Task<BladeGpuModeApplyResult> ApplyAsync(
        ushort productId,
        BladeGpuMode requested,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default,
        bool allowMuxChange = true, Func<bool>? displayAvailable = null) =>
        RunOperationAsync(() => ApplyCoreAsync(productId, requested, powerSource, cancellationToken, allowMuxChange, displayAvailable),
            cancellationToken, UncertainResult(requested), RestartRequiredResult(requested));

    private async Task<BladeGpuModeApplyResult> ApplyCoreAsync(
        ushort productId, BladeGpuMode requested, PowerSourceKind powerSource,
        CancellationToken cancellationToken, bool allowMuxChange, Func<bool>? displayAvailable)
    {
        if (!Enum.IsDefined(requested))
        {
            throw new ArgumentOutOfRangeException(nameof(requested));
        }
        if (_recoveryMarker.Exists) return UncertainResult(requested);

        var state = await ReadStateAsync(productId, cancellationToken).ConfigureAwait(false);
        var target = requested == BladeGpuMode.Auto
            ? BladeGpuModes.ResolveAutoTarget(state.Snapshot, powerSource)
            : requested;
        if (displayAvailable?.Invoke() == false)
            return BladeGpuModeResultMapper.Blocked(target, BladeGpuModeBlockReason.DisplayTopology);
        var reason = state.BlockReason(target);
        if (reason != BladeGpuModeBlockReason.None) return BladeGpuModeResultMapper.Blocked(target, reason);
        var releaseMux = target != BladeGpuMode.Discrete && state.Snapshot.MuxPresent &&
            state.Snapshot.Mux.Mode == BladeDisplayMuxMode.Discrete;
        if (releaseMux && !allowMuxChange)
            return BladeGpuModeResultMapper.Blocked(target, BladeGpuModeBlockReason.DiscreteRouteLocked);
        if (!releaseMux && BladeGpuModes.GetCurrentMode(state.Snapshot) == target)
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Success, target);

        await PauseCaptureAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        state = state with { Topology = _readTopology() };
        reason = displayAvailable?.Invoke() == false ? BladeGpuModeBlockReason.DisplayTopology : state.BlockReason(target);
        if (reason != BladeGpuModeBlockReason.None) return BladeGpuModeResultMapper.Blocked(target, reason);
        if (releaseMux)
        {
            // Release the panel route first; never disable the adapter before the restart.
            var release = await EnableAndRouteAsync(BladeGpuMode.Standard, state, cancellationToken, displayAvailable)
                .ConfigureAwait(false);
            return release with { Target = target };
        }

        return target == BladeGpuMode.Integrated
            ? await DisableDedicatedAsync(state, cancellationToken).ConfigureAwait(false)
            : await EnableAndRouteAsync(target, state, cancellationToken, displayAvailable).ConfigureAwait(false);
    }

    internal Task<BladeGpuModeApplyResult> RestoreDedicatedGpuAsync(CancellationToken cancellationToken = default) =>
        RunOperationAsync(() => RestoreDedicatedGpuCoreAsync(cancellationToken), cancellationToken,
            UncertainResult(BladeGpuMode.Standard), RestartRequiredResult(BladeGpuMode.Standard));

    private async Task<BladeGpuModeApplyResult> RestoreDedicatedGpuCoreAsync(CancellationToken cancellationToken)
    {
        var status = _getDedicatedStatus();
        if (status.BlockReason == DedicatedGpuModeBlockReason.NoDiscreteGraphics)
        {
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.NoDevice, BladeGpuMode.Standard);
        }

        if (status.DeviceState.IsFaulted())
        {
            var restart = await _restartDedicated(cancellationToken).ConfigureAwait(false);
            if (restart.Outcome is not (DedicatedGpuSwitchOutcome.Success or
                DedicatedGpuSwitchOutcome.RestartRequired))
            {
                return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Standard, restart, status.BlockReason);
            }
            if (restart.Outcome == DedicatedGpuSwitchOutcome.RestartRequired)
                return RestartRequiredResult(BladeGpuMode.Standard);

            status = _getDedicatedStatus();
            if (status.DeviceState.IsFaulted())
            {
                return new BladeGpuModeApplyResult(
                    BladeGpuModeApplyOutcome.RestartRequired,
                    BladeGpuMode.Standard,
                    BladeGpuModeBlockReason.DeviceFaulted,
                    status.ProblemCode);
            }
        }

        if (!status.IsActive && !_recoveryMarker.Exists)
        {
            _recoveryMarker.Clear();
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Success, BladeGpuMode.Standard);
        }

        var before = _readTopology();
        var result = await _setDedicatedEnabled(true, cancellationToken).ConfigureAwait(false);
        if (result.Outcome is not (DedicatedGpuSwitchOutcome.Success or
            DedicatedGpuSwitchOutcome.RestartRequired))
        {
            return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Standard, result, status.BlockReason);
        }
        if (result.Outcome == DedicatedGpuSwitchOutcome.RestartRequired)
            return RestartRequiredResult(BladeGpuMode.Standard);

        var verified = await WaitForAsync(() =>
        {
            var current = _getDedicatedStatus();
            return IsDedicatedGpuRunning(current) &&
                TopologyFailure(before, _readTopology()) == BladeGpuModeBlockReason.None;
        }, CancellationToken.None).ConfigureAwait(false);
        if (!verified)
        {
            return BladeGpuModeResultMapper.FromEnableVerification(
                BladeGpuMode.Standard,
                _getDedicatedStatus());
        }

        _recoveryMarker.Clear();
        return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Standard, result, status.BlockReason);
    }

    internal Task<BladeGpuModeApplyResult> RestoreDedicatedGpuSilentlyAsync(CancellationToken cancellationToken = default) =>
        RunOperationAsync(() => RestoreDedicatedGpuSilentlyCoreAsync(cancellationToken), cancellationToken,
            UncertainResult(BladeGpuMode.Standard), RestartRequiredResult(BladeGpuMode.Standard));

    private async Task<BladeGpuModeApplyResult> RestoreDedicatedGpuSilentlyCoreAsync(CancellationToken cancellationToken)
    {
        var status = _getDedicatedStatus();
        if (status.BlockReason == DedicatedGpuModeBlockReason.NoDiscreteGraphics)
        {
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.NoDevice, BladeGpuMode.Standard);
        }

        if (!status.IsActive && !_recoveryMarker.Exists)
        {
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Success, BladeGpuMode.Standard);
        }

        return SilentRestoreResult(await TryRestoreDedicatedAsync(true, cancellationToken, silently: true)
            .ConfigureAwait(false));
    }

    internal Task<BladeGpuModeApplyResult> RestartDedicatedGpuAsync(CancellationToken cancellationToken = default) =>
        RunOperationAsync(() => RestartDedicatedGpuCoreAsync(cancellationToken), cancellationToken,
            UncertainResult(BladeGpuMode.Standard), RestartRequiredResult(BladeGpuMode.Standard));

    private async Task<BladeGpuModeApplyResult> RestartDedicatedGpuCoreAsync(CancellationToken cancellationToken)
    {
        if (_recoveryMarker.Exists) return await RestoreDedicatedGpuCoreAsync(cancellationToken).ConfigureAwait(false);
        var result = await _restartDedicated(cancellationToken).ConfigureAwait(false);
        if (result.Outcome is DedicatedGpuSwitchOutcome.Success or DedicatedGpuSwitchOutcome.RestartRequired)
            _recoveryMarker.Clear();
        return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Standard, result, DedicatedGpuModeBlockReason.None);
    }

    internal async Task<BladeGpuModeApplyResult> RecoverDedicatedGpuAsync(CancellationToken cancellationToken = default)
    {
        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return new(BladeGpuModeApplyOutcome.Blocked, BladeGpuMode.Standard, ErrorCode: 170);
        try
        {
            if (IsPnpRestartPending()) return RestartRequiredResult(BladeGpuMode.Standard);
            // Recovery restarts the adapter only; it must not change a saved MUX route or an uncertain write.
            if (_operationUncertain || _recoveryMarker.Exists) return UncertainResult(BladeGpuMode.Standard);
            DedicatedGpuModeStatus status;
            try
            {
                status = await Task.Run(_getRecoveryStatus, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new(BladeGpuModeApplyOutcome.Failed, BladeGpuMode.Standard, ErrorCode: 1460);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (status.BlockReason == DedicatedGpuModeBlockReason.NoDiscreteGraphics)
                return new(BladeGpuModeApplyOutcome.NoDevice, BladeGpuMode.Standard);
            if (status.DeviceState.IsDisabled())
                return new(BladeGpuModeApplyOutcome.Blocked, BladeGpuMode.Standard);
            var result = await _recoverDedicated(cancellationToken).ConfigureAwait(false);
            _recoveryMarker.Clear();
            return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Standard, result, DedicatedGpuModeBlockReason.None);
        }
        catch (DedicatedGpuOperationUncertainException)
        {
            _operationUncertain = true;
            return UncertainResult(BladeGpuMode.Standard);
        }
        finally { EndOperation(); }
    }

    /// <summary>
    /// Reconciles states that older builds could leave behind. A dGPU disabled on a
    /// model without an admitted MUX is re-enabled silently; user-initiated integrated
    /// mode on a MUX model is left alone. Unknown writers require a verified new boot.
    /// </summary>
    internal Task<BladeGpuModeApplyResult?> ReconcileAsync(
        ushort productId,
        CancellationToken cancellationToken = default) =>
        RunOperationAsync<BladeGpuModeApplyResult?>(() => ReconcileCoreAsync(productId, cancellationToken),
            cancellationToken, UncertainResult(BladeGpuMode.Standard), RestartRequiredResult(BladeGpuMode.Standard));

    private async Task<BladeGpuModeApplyResult?> ReconcileCoreAsync(ushort productId, CancellationToken cancellationToken)
    {
        if (productId == 0)
        {
            return null;
        }

        if (_recoveryMarker.Exists)
        {
            return SilentRestoreResult(await TryRestoreDedicatedAsync(true, cancellationToken, silently: true)
                .ConfigureAwait(false));
        }

        var status = _getDedicatedStatus();
        if (!status.IsActive || BladeGpuModelCapabilities.SupportsDedicatedGpuPnpSwitch(productId))
        {
            return null;
        }

        return SilentRestoreResult(await TryRestoreDedicatedAsync(true, cancellationToken, silently: true)
            .ConfigureAwait(false));
    }

    private BladeGpuModeApplyResult SilentRestoreResult(bool restored) =>
        _recoveryMarker.PnpRestartRequired ? RestartRequiredResult(BladeGpuMode.Standard) : new(
            restored ? BladeGpuModeApplyOutcome.Success : BladeGpuModeApplyOutcome.Blocked,
            BladeGpuMode.Standard, restored ? BladeGpuModeBlockReason.None : BladeGpuModeBlockReason.Unsupported);

    private static BladeGpuModeApplyResult RestartRequiredResult(BladeGpuMode target) =>
        new(BladeGpuModeApplyOutcome.RestartRequired, target);

    private bool IsPnpRestartPending()
    {
        if (!_recoveryMarker.PnpRestartRequired) return false;
        if (!_recoveryMarker.CanRecoverAfterRestart()) return true;
        _recoveryMarker.Clear();
        if (_recoveryMarker.Exists) return true;
        _operationUncertain = false;
        return false;
    }

    private static BladeGpuModeApplyResult UncertainResult(BladeGpuMode target) =>
        new(BladeGpuModeApplyOutcome.RollbackFailed, target, BladeGpuModeBlockReason.Unsupported,
            DedicatedGpuOperationUncertainException.PendingError);

    private async Task<T> TrackWriteAsync<T>(Func<Task<T>> write)
    {
        await PauseCaptureAsync().ConfigureAwait(false);
        var created = !_recoveryMarker.Exists;
        var pnpRestartRequired = _recoveryMarker.PnpRestartRequired;
        if (!_recoveryMarker.TryPrepareWrite())
            throw new IOException("The GPU recovery record could not be saved; no operation was dispatched.");
        try
        {
            var result = await write().ConfigureAwait(false);
            if (pnpRestartRequired && result is DedicatedGpuSwitchResult { Outcome: DedicatedGpuSwitchOutcome.Failed })
                _operationUncertain = true;
            else if ((pnpRestartRequired || result is DedicatedGpuSwitchResult { Outcome: DedicatedGpuSwitchOutcome.RestartRequired }) &&
                !_recoveryMarker.TryMarkPnpRestartRequired())
                throw new IOException("The PnP restart requirement could not be saved.");
            if (created && (result is null || result is DedicatedGpuSwitchResult
                { Outcome: DedicatedGpuSwitchOutcome.Cancelled or DedicatedGpuSwitchOutcome.Blocked or
                    DedicatedGpuSwitchOutcome.NoDevice or DedicatedGpuSwitchOutcome.DeviceFaulted }))
                _recoveryMarker.Clear();
            return result;
        }
        catch (OperationCanceledException)
        {
            if (pnpRestartRequired && !_recoveryMarker.TryMarkPnpRestartRequired())
                throw new DedicatedGpuOperationUncertainException("The PnP restart requirement could not be saved.");
            if (created) _recoveryMarker.Clear();
            throw;
        }
        catch (DedicatedGpuOperationUncertainException) { throw; }
        catch (Exception exception)
        {
            throw new DedicatedGpuOperationUncertainException("GPU write terminal state is unknown.", exception);
        }
    }

    private async Task<T> RunOperationAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken,
        T uncertainResult, T restartRequiredResult)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsPnpRestartPending()) return restartRequiredResult;
            if (_operationUncertain && !_recoveryMarker.CanRecoverAfterRestart()) return uncertainResult;
            _operationUncertain = false;
            return await operation().ConfigureAwait(false);
        }
        catch (DedicatedGpuOperationUncertainException)
        {
            _operationUncertain = true;
            return uncertainResult;
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task PauseCaptureAsync()
    {
        if (_capturePaused) return;
        _capturePaused = true;
        await _capture.PauseForSwitchAsync().ConfigureAwait(false);
    }

    private void EndOperation()
    {
        if (_capturePaused)
        {
            _capturePaused = false;
            _capture.ResumeAfterSwitch();
        }
        _operationGate.Release();
    }

    private async Task<BladeGpuModeApplyResult> DisableDedicatedAsync(
        BladeGpuModeState state,
        CancellationToken cancellationToken)
    {
        if (!_recoveryMarker.TryWrite(state.Snapshot))
        {
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Failed, BladeGpuMode.Integrated);
        }

        DedicatedGpuSwitchResult result;
        try
        {
            result = await _setDedicatedEnabled(false, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The backends only propagate cancellation before dispatch.
            result = new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Cancelled);
        }
        if (result.Outcome is DedicatedGpuSwitchOutcome.Cancelled or DedicatedGpuSwitchOutcome.Blocked or
            DedicatedGpuSwitchOutcome.NoDevice or DedicatedGpuSwitchOutcome.DeviceFaulted)
        {
            _recoveryMarker.Clear();
            return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Integrated, result,
                result.Outcome == DedicatedGpuSwitchOutcome.Blocked ? _getDedicatedStatus().BlockReason : state.Dedicated.BlockReason)
                with { Stage = BladeGpuModeStage.DisableAdapter };
        }

        var failure = result.Outcome == DedicatedGpuSwitchOutcome.Failed
            ? new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Failed, BladeGpuMode.Integrated,
                BladeGpuModeBlockReason.AdapterState, result.ExitCode) { Stage = BladeGpuModeStage.DisableAdapter }
            : await VerifyAsync(BladeGpuMode.Integrated, BladeGpuModeStage.VerifyDisabled, state.Topology,
                cancellationToken).ConfigureAwait(false);
        if (failure is { } cause)
        {
            var recovered = await TryRestoreDedicatedAsync(true, CancellationToken.None, expected: state.Topology)
                .ConfigureAwait(false);
            return RollbackResult(cause, recovered);
        }

        _recoveryMarker.Clear();
        return BladeGpuModeResultMapper.FromDedicated(BladeGpuMode.Integrated, result, state.Dedicated.BlockReason);
    }

    private async Task<BladeGpuModeApplyResult> EnableAndRouteAsync(
        BladeGpuMode target,
        BladeGpuModeState state,
        CancellationToken cancellationToken,
        Func<bool>? displayAvailable)
    {
        var before = state.Topology;
        var dgpuWasDisabled = !state.Snapshot.DedicatedGpuEnabled;

        if (dgpuWasDisabled)
        {
            var enable = await _setDedicatedEnabled(true, cancellationToken).ConfigureAwait(false);
            if (enable.Outcome is not (DedicatedGpuSwitchOutcome.Success or
                DedicatedGpuSwitchOutcome.RestartRequired))
            {
                return BladeGpuModeResultMapper.FromDedicated(target, enable, state.Dedicated.BlockReason)
                    with { Stage = BladeGpuModeStage.EnableAdapter };
            }

            if (enable.Outcome == DedicatedGpuSwitchOutcome.RestartRequired)
                return RestartRequiredResult(target);
            var failure = await VerifyAsync(target, BladeGpuModeStage.VerifyEnabled, before, cancellationToken)
                .ConfigureAwait(false);
            if (failure is { } cause)
            {
                var recovered = await TryRestoreDedicatedAsync(false, CancellationToken.None, expected: before)
                    .ConfigureAwait(false);
                return RollbackResult(cause, recovered);
            }
            _recoveryMarker.Clear();
            if (displayAvailable?.Invoke() == false)
                return BladeGpuModeResultMapper.Blocked(target, BladeGpuModeBlockReason.DisplayTopology);
            if (target == BladeGpuMode.Discrete && state.Snapshot.Mux.Mode != BladeDisplayMuxMode.Discrete)
            {
                // The adapter may have changed the active outputs during PnP startup.
                var refreshed = await _readMux(cancellationToken).ConfigureAwait(false);
                state = state with
                {
                    Snapshot = state.Snapshot with { DedicatedGpuEnabled = true, Mux = refreshed },
                    Topology = _readTopology(),
                };
                var reason = state.BlockReason(target);
                if (reason != BladeGpuModeBlockReason.None) return BladeGpuModeResultMapper.Blocked(target, reason);
                before = state.Topology;
            }
        }

        var mux = state.Snapshot.Mux;
        if ((target == BladeGpuMode.Standard && (!state.Snapshot.MuxPresent ||
                mux.Mode is BladeDisplayMuxMode.Hybrid or BladeDisplayMuxMode.Dds)) ||
            (target == BladeGpuMode.Discrete && mux.Mode == BladeDisplayMuxMode.Discrete))
        {
            _recoveryMarker.Clear();
            return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Success, target);
        }

        BladeDisplayMuxMode? targetMux = target == BladeGpuMode.Standard
            ? BladeDisplayMuxModes.GetStandardMode(mux.Capabilities)
            : BladeDisplayMuxModes.Supports(mux.Capabilities, BladeDisplayMuxMode.Discrete)
                ? BladeDisplayMuxMode.Discrete
                : null;
        if (targetMux is null)
        {
            return BladeGpuModeResultMapper.Blocked(target, BladeGpuModeBlockReason.NoMux);
        }

        if (displayAvailable?.Invoke() == false)
            return BladeGpuModeResultMapper.Blocked(target, BladeGpuModeBlockReason.DisplayTopology);
        var muxResult = await _setMux(targetMux.Value, cancellationToken).ConfigureAwait(false);
        if (muxResult.Outcome is not (BladeDisplayMuxSwitchOutcome.Success or
            BladeDisplayMuxSwitchOutcome.RestartRequired))
        {
            var failed = BladeGpuModeResultMapper.FromMux(target, muxResult) with { Stage = BladeGpuModeStage.SetMux };
            if (failed.Outcome == BladeGpuModeApplyOutcome.RolledBack &&
                await VerifyAsync(target, BladeGpuModeStage.VerifyMux, before, CancellationToken.None).ConfigureAwait(false) is not null)
                return failed with { Outcome = BladeGpuModeApplyOutcome.RollbackFailed };
            return failed;
        }

        var topologyFailure = await VerifyAsync(target, BladeGpuModeStage.VerifyMux, before, cancellationToken)
            .ConfigureAwait(false);
        if (topologyFailure is { } muxFailure)
        {
            var recovered = await TryRestoreMuxAsync(mux.Mode, before, CancellationToken.None)
                .ConfigureAwait(false);
            return RollbackResult(muxFailure, recovered);
        }

        _recoveryMarker.Clear();
        return muxResult.Outcome == BladeDisplayMuxSwitchOutcome.RestartRequired
            ? new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.RestartRequired, target)
            : new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Success, target);
    }

    private async Task<bool> TryRestoreDedicatedAsync(bool enabled, CancellationToken cancellationToken,
        bool silently = false, WindowsDisplayTopologySnapshot? expected = null)
    {
        try
        {
            var before = _readTopology();
            // Never undo an enable by disabling a GPU that has acquired an active output.
            if (!enabled && (!before.IsKnown || before.HasExternalDisplay || !before.InternalDisplayRouteKnown ||
                WindowsDisplayTopology.IsDiscreteAdapter(before.InternalAdapterName) ||
                _getDedicatedStatus().BlockReason == DedicatedGpuModeBlockReason.InternalDisplayUsesDiscreteGpu))
                return false;
            var result = silently
                ? await _trySetDedicatedEnabledSilently(enabled, cancellationToken).ConfigureAwait(false)
                : await _setDedicatedEnabled(enabled, cancellationToken).ConfigureAwait(false);
            if (result is not { Outcome: DedicatedGpuSwitchOutcome.Success or
                DedicatedGpuSwitchOutcome.RestartRequired })
            {
                return false;
            }

            var verified = await WaitForAsync(() =>
            {
                var current = _getDedicatedStatus();
                return (enabled ? IsDedicatedGpuRunning(current) : current.IsActive) &&
                    TopologyFailure(expected ?? before, _readTopology(), disabling: !enabled) == BladeGpuModeBlockReason.None;
            }, CancellationToken.None).ConfigureAwait(false);
            if (verified) _recoveryMarker.Clear();
            return verified;
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

    private async Task<bool> TryRestoreMuxAsync(
        BladeDisplayMuxMode original,
        WindowsDisplayTopologySnapshot before,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _setMux(original, cancellationToken).ConfigureAwait(false);
            if (result.Outcome is not (BladeDisplayMuxSwitchOutcome.Success or
                BladeDisplayMuxSwitchOutcome.RestartRequired))
            {
                return false;
            }

            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    var restored = await _readMux(cancellationToken).ConfigureAwait(false);
                    if (restored.IsSupported && restored.Mode == original &&
                        TopologyFailure(before, _readTopology()) == BladeGpuModeBlockReason.None)
                    {
                        return true;
                    }
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    return false;
                }

                if (elapsed.Elapsed >= _postCheckTimeout)
                {
                    return false;
                }

                await _delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

    private async Task<bool> WaitForAsync(Func<bool> predicate, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (predicate())
            {
                return true;
            }

            if (elapsed.Elapsed >= _postCheckTimeout)
            {
                return false;
            }

            await _delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<BladeGpuModeApplyResult?> VerifyAsync(BladeGpuMode target, BladeGpuModeStage stage,
        WindowsDisplayTopologySnapshot before, CancellationToken token)
    {
        var reason = BladeGpuModeBlockReason.None;
        var code = 0;
        try
        {
            if (await WaitForAsync(() =>
            {
                code = 0;
                reason = TopologyFailure(before, _readTopology(), stage == BladeGpuModeStage.VerifyDisabled);
                if (stage != BladeGpuModeStage.VerifyMux)
                {
                    var current = _getDedicatedStatus();
                    if (current.DeviceState.IsFaulted())
                    {
                        reason = BladeGpuModeBlockReason.DeviceFaulted;
                        code = current.ProblemCode;
                    }
                    else if (current.IsActive != (stage == BladeGpuModeStage.VerifyDisabled))
                        reason = BladeGpuModeBlockReason.AdapterState;
                }
                return reason == BladeGpuModeBlockReason.None;
            }, token).ConfigureAwait(false)) return null;
        }
        catch (OperationCanceledException)
        {
            reason = BladeGpuModeBlockReason.Cancelled;
            code = 1223; // ERROR_CANCELLED
        }
        catch (Exception error) when (RazerCapabilityClient.IsExpectedHardwareException(error))
        {
            reason = BladeGpuModeBlockReason.DisplayTopology;
            code = error is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode : error.HResult;
        }
        return new BladeGpuModeApplyResult(BladeGpuModeApplyOutcome.Failed, target, reason,
            code == 0 ? 1460 : code) { Stage = stage }; // ERROR_TIMEOUT if polling exhausted its budget.
    }

    private static BladeGpuModeApplyResult RollbackResult(BladeGpuModeApplyResult failure, bool recovered) =>
        failure with { Outcome = recovered ? BladeGpuModeApplyOutcome.RolledBack : BladeGpuModeApplyOutcome.RollbackFailed };

    private static BladeGpuModeSnapshot BuildSnapshot(
        ushort productId,
        DedicatedGpuModeStatus dedicated,
        BladeDisplayMuxStatus mux)
    {
        var faulted = dedicated.DeviceState.IsFaulted();
        return new BladeGpuModeSnapshot(
            DedicatedGpuSupported: !faulted &&
                dedicated.IsSupported &&
                dedicated.BlockReason == DedicatedGpuModeBlockReason.None,
            DedicatedGpuEnabled: !dedicated.IsActive,
            Mux: mux,
            PnpSwitchAllowed: BladeGpuModelCapabilities.SupportsDedicatedGpuPnpSwitch(productId));
    }

    private static bool IsDedicatedGpuRunning(DedicatedGpuModeStatus status) =>
        !status.IsActive && !status.DeviceState.IsFaulted();

    private static BladeGpuModeBlockReason TopologyFailure(WindowsDisplayTopologySnapshot before,
        WindowsDisplayTopologySnapshot after, bool disabling = false)
    {
        if (!after.IsKnown) return BladeGpuModeBlockReason.DisplayTopology;
        if ((before.HasActiveInternalDisplay || disabling) && !after.HasActiveInternalDisplay)
            return BladeGpuModeBlockReason.InternalDisplayUnavailable;
        if (before.HasExternalDisplay && !after.HasExternalDisplay) return BladeGpuModeBlockReason.ExternalDisplayLost;
        if (!after.HasActiveInternalDisplay && !after.HasExternalDisplay) return BladeGpuModeBlockReason.DisplayTopology;
        if (disabling && after.HasExternalDisplay) return BladeGpuModeBlockReason.ExternalDisplay;
        if ((disabling || before.InternalDisplayRouteKnown) && !after.InternalDisplayRouteKnown)
            return BladeGpuModeBlockReason.DisplayTopology;
        if (disabling && WindowsDisplayTopology.IsDiscreteAdapter(after.InternalAdapterName))
            return BladeGpuModeBlockReason.InternalDisplayUnsupported;
        return BladeGpuModeBlockReason.None;
    }
}
