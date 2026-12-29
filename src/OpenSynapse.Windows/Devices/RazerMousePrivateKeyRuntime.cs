using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Switches a mouse into driver mode and keeps its DPI buttons working once the
/// firmware stops acting on them. Driver mode is what turns the DPI, profile and
/// clutch keys into report 4 private keys; in normal mode the firmware acts on
/// the key and only reports the result, so no macro trigger ever arrives.
/// </summary>
internal sealed class RazerMousePrivateKeyRuntime
{
    private const ushort RazerVendorId = 0x1532;
    // Mouse manifests rarely declare the mode builders; 0x1F is the transaction
    // Razer's own protocol-25 bundle sends for them.
    private const byte TransactionId = 0x1F;
    private const byte DpiStorage = 0x01;
    private const byte RzDevice30DpiStageDataSize = 0x50;
    private const byte DriverDeviceMode = 0x03;
    private const byte NormalDeviceMode = 0x00;
    private const byte DefaultModeTransaction = 0x00;
    private const byte DpiStageUpKey = 32;
    private const byte DpiStageDownKey = 33;
    private const byte DpiCycleKey = 82;
    private static readonly TimeSpan DeviceWait = TimeSpan.FromMilliseconds(300);
    // A replugged dongle forgets the mode, so an enabled mouse is verified again
    // without turning every refresh into a query.
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);

    private readonly IRazerFeatureTransport _transport;
    private readonly IDriverModeOwnershipStore? _modeStore;
    private readonly Func<CancellationToken, Task<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>> _findInterfaces;
    private readonly Action<string>? _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _retryDelay;
    private readonly Func<bool>? _isDeviceIoPaused;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Dictionary<ushort, string> _paths = [];
    // The last mode this run observed, so a periodic refresh cannot turn into a
    // stream of device reads, and the mode each pid had before this run took it
    // over. Only an entry here is a mode this run may write back on exit.
    private readonly Dictionary<ushort, bool> _applied = [];
    private readonly Dictionary<ushort, byte> _originalModes = [];
    private readonly Dictionary<ushort, byte> _activeStage = [];
    private readonly Dictionary<ushort, DateTime> _verifiedAt = [];
    // The mode pair is not uniform across mice: legacy firmware answers 00:84/00:04,
    // every rzDevice30 mouse answers 01:82/01:02. Probe once, then keep the winner.
    private readonly Dictionary<ushort, (bool Protocol25, byte Transaction)> _modeFrames = [];
    private readonly HashSet<ushort> _unreadableModes = [];
    // A manual "restore normal mode" must survive the 30-second re-check, or the
    // button would undo itself while the private-key binding is still enabled.
    private readonly HashSet<ushort> _restoreRequested = [];
    // The last full set of pids that need driver mode, so a retry cannot drop the
    // devices a concurrent caller already armed.
    private HashSet<ushort> _wanted = [];
    private readonly Dictionary<ushort, byte> _pendingRecovery = [];
    // Driver modes observed during a system pause that were not owned by this
    // run. They are temporarily returned to normal mode to stop device wake
    // traffic and restored only after I/O resumes.
    private readonly Dictionary<ushort, byte> _pauseRestoreModes = [];
    private Func<ushort, CancellationToken, Task<bool>>? _prepareHost;
    private Func<ushort, CancellationToken, Task>? _stopHost;
    private bool _retrying;
    private bool _recovered;

    internal RazerMousePrivateKeyRuntime(
        Action<string>? log = null,
        IRazerFeatureTransport? transport = null,
        Func<CancellationToken, Task<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>>? findInterfaces = null,
        IDriverModeOwnershipStore? modeStore = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Func<bool>? isDeviceIoPaused = null)
    {
        _log = log;
        _transport = transport ?? new RazerFeatureTransport();
        _findInterfaces = findInterfaces ?? (token => WindowsHidDiscovery.FindVendorInterfacesAsync(RazerVendorId, token));
        _modeStore = modeStore;
        _retryDelay = retryDelay ?? Task.Delay;
        _isDeviceIoPaused = isDeviceIoPaused;
    }

    internal enum DeviceModeAction
    {
        None,
        Write,
        Release,
        Unreadable,
    }

    internal bool IsDriverMode(ushort productId)
    {
        lock (_gate)
        {
            return _originalModes.ContainsKey(productId) && _applied.GetValueOrDefault(productId);
        }
    }

    internal bool HasPendingModeRestore
    {
        get
        {
            lock (_gate) return _originalModes.Count != 0 || _pendingRecovery.Count != 0;
        }
    }

    internal bool IsNormalModeRestoreRequested(ushort productId)
    {
        lock (_gate) return _restoreRequested.Contains(productId);
    }

    /// <summary>
    /// Brings the mice that carry a private-key binding into driver mode. A mode
    /// that this run did not write - Razer Synapse holding the same mouse, or a
    /// firmware default - is observed and left alone.
    /// </summary>
    internal async Task SyncAsync(
        IReadOnlyCollection<ushort> wanted,
        CancellationToken cancellationToken,
        Func<ushort, CancellationToken, Task<bool>>? prepareHost = null,
        Func<ushort, CancellationToken, Task>? stopHost = null)
    {
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lifetime.IsCancellationRequested) return;
            lock (_gate)
            {
                _wanted = [..wanted];
                _prepareHost = prepareHost;
                _stopHost = stopHost;
            }
            if (!_recovered && _modeStore is not null)
            {
                _recovered = true;
                foreach (var (productId, mode) in _modeStore.Load()) _pendingRecovery[productId] = mode;
            }
            if (_isDeviceIoPaused?.Invoke() != true)
                await RestorePausedModesCoreAsync(cancellationToken).ConfigureAwait(false);
            await SyncCoreAsync(wanted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _syncGate.Release();
            EnsureRetry();
        }
    }

    /// <summary>
    /// Lock and idle suspension must take the same device-side path as an app
    /// exit. SyncAsync([], ...) only restores modes owned by this runtime, so a
    /// mouse that another Synapse session left in driver mode would keep emitting
    /// device traffic. Temporarily return those mice to normal mode and remember
    /// the observed driver state for resume.
    /// </summary>
    internal async Task<bool> SuspendConnectedMiceAsync(
        IReadOnlyCollection<ushort> connectedProductIds,
        CancellationToken cancellationToken)
    {
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lifetime.IsCancellationRequested) return false;
            var succeeded = true;
            foreach (var productId in connectedProductIds.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!CanManageDriverMode(productId)) continue;
                bool owned;
                lock (_gate)
                {
                    owned = _originalModes.ContainsKey(productId) ||
                        _pendingRecovery.ContainsKey(productId) ||
                        _pauseRestoreModes.ContainsKey(productId);
                }
                if (owned)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode suspend skipped: runtime still owns mode recovery");
                    continue;
                }

                using var calibrationExclusion =
                    RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
                if (calibrationExclusion is null)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode suspend skipped: device mode is busy");
                    continue;
                }
                var paths = await ResolvePathsAsync(productId, cancellationToken).ConfigureAwait(false);
                if (paths.Count == 0)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode suspend skipped: no feature path");
                    continue;
                }
                var mode = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
                if (mode is not { } currentMode)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode suspend skipped: mode is unreadable");
                    continue;
                }
                if (currentMode != DriverDeviceMode)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode is already 0x{currentMode:X2} for system suspend");
                    continue;
                }

                var written = await WriteModeAsync(
                    productId, NormalDeviceMode, cancellationToken).ConfigureAwait(false);
                var readback = written
                    ? NormalDeviceMode
                    : await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
                if (readback == NormalDeviceMode)
                {
                    lock (_gate) _pauseRestoreModes[productId] = DriverDeviceMode;
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode 0x03 -> 0x00 for system suspend");
                }
                else
                {
                    succeeded = false;
                    _log?.Invoke(
                        $"1532:{productId:X4} device mode could not enter suspend state; " +
                        $"readback is {(readback is { } value ? $"0x{value:X2}" : "unknown")}");
                }
            }
            return succeeded;
        }
        finally { _syncGate.Release(); }
    }

    /// <summary>
    /// Restores only the driver modes this runtime temporarily released for a
    /// system pause. A failure stays pending and is retried by the normal
    /// device-mode retry loop after input resumes.
    /// </summary>
    internal async Task<bool> ResumePausedMiceAsync(CancellationToken cancellationToken)
    {
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (_isDeviceIoPaused?.Invoke() == true) return false;
            var restored = await RestorePausedModesCoreAsync(cancellationToken).ConfigureAwait(false);
            EnsureRetry();
            return restored;
        }
        finally { _syncGate.Release(); }
    }

    private async Task<bool> RestorePausedModesCoreAsync(CancellationToken cancellationToken)
    {
        ushort[] pending;
        lock (_gate) pending = _pauseRestoreModes.Keys.ToArray();
        if (pending.Length == 0) return true;

        var succeeded = true;
        foreach (var productId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var calibrationExclusion =
                RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
            if (calibrationExclusion is null)
            {
                succeeded = false;
                continue;
            }

            byte target;
            lock (_gate)
            {
                if (!_pauseRestoreModes.TryGetValue(productId, out target)) continue;
            }
            var current = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                succeeded = false;
                continue;
            }
            if (current == target)
            {
                lock (_gate) _pauseRestoreModes.Remove(productId);
                continue;
            }
            // Another owner changed the mode while we were suspended. Leave its
            // choice alone rather than overwriting an unrelated firmware state.
            if (current != NormalDeviceMode)
            {
                lock (_gate) _pauseRestoreModes.Remove(productId);
                continue;
            }
            if (!await WriteModeAsync(productId, target, cancellationToken).ConfigureAwait(false))
            {
                succeeded = false;
                continue;
            }
            lock (_gate) _pauseRestoreModes.Remove(productId);
            _log?.Invoke(
                $"1532:{productId:X4} device mode 0x00 -> 0x{target:X2} after system resume");
        }
        return succeeded;
    }

    private async Task SyncCoreAsync(
        IReadOnlyCollection<ushort> wanted,
        CancellationToken cancellationToken)
    {
        // An empty request is the pause/release path. Any non-empty request is
        // an attempt to arm private keys and must not write hardware while the
        // session is locked or the user is idle.
        if (wanted.Count > 0 && _isDeviceIoPaused?.Invoke() == true)
        {
            return;
        }
        if (_pendingRecovery.Count > 0)
            await RecoverPersistedAsync(cancellationToken).ConfigureAwait(false);
        var targets = new HashSet<ushort>(wanted.Where(CanManageDriverMode));
        lock (_gate)
        {
            targets.UnionWith(_applied.Keys);
            targets.UnionWith(_originalModes.Keys);
        }

        foreach (var productId in targets)
        {
            if (_pendingRecovery.ContainsKey(productId)) continue;
            var paths = await ResolvePathsAsync(productId, cancellationToken).ConfigureAwait(false);
            using var maintenance = paths.Count == 0 ? null :
                RazerPeripheralFirmwareMaintenance.TryEnterOperation(productId, paths[0]);
            if (paths.Count > 0 && maintenance is null) continue;
            using var calibrationExclusion = RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
            if (calibrationExclusion is null) continue;
            var enable = wanted.Contains(productId) && CanManageDriverMode(productId);
            if (enable && _isDeviceIoPaused?.Invoke() == true)
            {
                continue;
            }
            if (!enable)
            {
                lock (_gate)
                {
                    _restoreRequested.Remove(productId);
                }
            }
            else
            {
                lock (_gate)
                {
                    enable = !_restoreRequested.Contains(productId);
                }
            }
            bool owned;
            bool verified;
            lock (_gate)
            {
                owned = _originalModes.ContainsKey(productId);
                verified = _applied.TryGetValue(productId, out var applied) && applied == enable &&
                    DateTime.UtcNow - _verifiedAt.GetValueOrDefault(productId) < RecheckInterval;
            }
            // An external owner is left alone, including its input hooks.
            if (verified && !owned) continue;
            var mode = verified && enable ? DriverDeviceMode
                : await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
            if (enable && mode == DriverDeviceMode && !owned)
            {
                lock (_gate)
                {
                    _applied[productId] = true;
                    _verifiedAt[productId] = DateTime.UtcNow;
                }
                _log?.Invoke($"1532:{productId:X4} driver mode belongs to another owner; left alone");
                continue;
            }
            if (mode is null)
            {
                if (_stopHost is not null) await _stopHost(productId, cancellationToken).ConfigureAwait(false);
                lock (_gate) _applied[productId] = false;
                continue;
            }
            if (enable && _prepareHost is not null)
                enable = await _prepareHost(productId, cancellationToken).ConfigureAwait(false);
            if (!enable && _stopHost is not null)
                await _stopHost(productId, cancellationToken).ConfigureAwait(false);
            if (!enable && !owned)
            {
                lock (_gate)
                {
                    if (!wanted.Contains(productId)) _applied.Remove(productId);
                    else _applied[productId] = false;
                }
                continue;
            }
            byte target;
            lock (_gate) target = enable ? DriverDeviceMode : _originalModes[productId];
            if (enable && !owned)
            {
                // Journal before the write: a timeout or crash may follow a successful device write.
                try { _modeStore?.Save(productId, mode.Value); }
                catch
                {
                    if (_stopHost is not null) await _stopHost(productId, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                lock (_gate) _originalModes[productId] = mode.Value;
            }
            if ((enable || mode == DriverDeviceMode) && mode != target &&
                !await WriteModeAsync(productId, target, cancellationToken).ConfigureAwait(false))
            {
                lock (_gate) _applied[productId] = false;
                if (_stopHost is not null) await _stopHost(productId, cancellationToken).ConfigureAwait(false);
                continue;
            }
            lock (_gate)
            {
                _applied[productId] = enable;
                _verifiedAt[productId] = DateTime.UtcNow;
                if (!enable)
                {
                    _originalModes.Remove(productId);
                    _activeStage.Remove(productId);
                }
            }
            if (enable) RazerDeviceModeOwnership.Acquire(productId);
            else
            {
                RazerDeviceModeOwnership.Release(productId);
                _modeStore?.Remove(productId);
            }
            if (mode != target)
                _log?.Invoke($"1532:{productId:X4} device mode 0x{mode:X2} -> 0x{target:X2}" +
                    (enable ? " for a private-key macro" : string.Empty));
            if (!enable || verified) continue;
            var table = await ReadStagesAsync(productId, cancellationToken).ConfigureAwait(false);
            if (table is not null)
            {
                lock (_gate)
                {
                    _activeStage[productId] = table[1];
                }
            }
        }

    }

    /// <summary>
    /// A wireless mouse stops answering feature reports while it sleeps, so the
    /// boot-time sync fails and used to wait for the user's first key press. Keep
    /// the switch in the background instead of making it part of that press.
    /// </summary>
    private void EnsureRetry()
    {
        if (_isDeviceIoPaused?.Invoke() == true) return;
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested || _retrying || !NeedsRetryCore())
            {
                return;
            }
            _retrying = true;
        }
        _ = RetryAsync();
    }

    private async Task RetryAsync()
    {
        var delay = TimeSpan.FromSeconds(2);
        try
        {
            while (true)
            {
                try
                {
                    await _retryDelay(delay, _lifetime.Token).ConfigureAwait(false);
                    if (_isDeviceIoPaused?.Invoke() == true)
                    {
                        return;
                    }
                    // Slow down once an unattended dongle stays silent: the switch
                    // itself is cheap, a failed probe is not.
                    delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
                    await _syncGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
                    try
                    {
                        HashSet<ushort> wanted;
                        lock (_gate)
                        {
                            if (!NeedsRetryCore())
                            {
                                return;
                            }
                            wanted = [.._wanted];
                        }
                        // Read the desired set after acquiring the gate; a deleted binding
                        // must not be rearmed by a retry queued before its removal.
                        if (_isDeviceIoPaused?.Invoke() != true)
                            await RestorePausedModesCoreAsync(_lifetime.Token).ConfigureAwait(false);
                        await SyncCoreAsync(wanted, _lifetime.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _syncGate.Release();
                    }
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    try { _log?.Invoke($"mouse driver-mode retry failed: {exception.Message}"); }
                    catch
                    {
                        // A failing logger must not fault the detached retry loop.
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _retrying = false;
            }
            EnsureRetry();
        }
    }

    internal static bool NeedsRetry(
        IReadOnlyCollection<ushort> wanted,
        IReadOnlyDictionary<ushort, bool> applied) =>
        wanted.Any(productId =>
            CanManageDriverMode(productId) &&
            !applied.GetValueOrDefault(productId));

    private bool NeedsRetryCore() => _pendingRecovery.Count > 0 || _pauseRestoreModes.Count > 0 ||
        NeedsRetry(_wanted.Except(_restoreRequested).ToArray(), _applied) ||
        _originalModes.Keys.Any(productId => !_wanted.Contains(productId) ||
            !_applied.GetValueOrDefault(productId));

    // Decides what a sync does for one device. Equal modes never write: a driver
    // mode this run did not set belongs to whoever set it.
    internal static DeviceModeAction Decide(byte? current, bool enable, bool owned)
    {
        if (current is not { } mode)
        {
            return DeviceModeAction.Unreadable;
        }
        if ((mode == DriverDeviceMode) == enable)
        {
            return DeviceModeAction.None;
        }
        return !enable && !owned ? DeviceModeAction.Release : DeviceModeAction.Write;
    }

    /// <summary>
    /// Hands every mouse this run moved to driver mode back to the mode it had
    /// before, so a mode another owner set is never overwritten on exit.
    /// </summary>
    internal async Task ResetAsync()
    {
        _lifetime.Cancel();
        await _syncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            KeyValuePair<ushort, byte>[] restore;
            lock (_gate)
            {
                restore = _originalModes.ToArray();
                _pauseRestoreModes.Clear();
            }
            if (restore.Length == 0)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            foreach (var (productId, original) in restore)
            {
                using var calibrationExclusion = RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
                if (calibrationExclusion is null) continue;
                try
                {
                    if (_stopHost is not null) await _stopHost(productId, timeout.Token).ConfigureAwait(false);
                    if (!await WriteModeAsync(productId, original, timeout.Token).ConfigureAwait(false))
                    {
                        continue;
                    }
                    lock (_gate)
                    {
                        _applied[productId] = original == DriverDeviceMode;
                        _originalModes.Remove(productId);
                        _activeStage.Remove(productId);
                    }
                    RazerDeviceModeOwnership.Release(productId);
                    _modeStore?.Remove(productId);
                }
                catch (Exception exception) when (
                    exception is Win32Exception or IOException or OperationCanceledException)
                {
                    _log?.Invoke(
                        $"1532:{productId:X4} could not restore device mode 0x{original:X2}: {exception.Message}");
                }
            }
        }
        finally { _syncGate.Release(); }
    }

    /// <summary>
    /// Repairs a mouse a previous run left in driver mode. A device that has
    /// gone away keeps its record so the next launch can try again.
    /// </summary>
    private async Task RecoverPersistedAsync(CancellationToken cancellationToken)
    {
        foreach (var (productId, original) in _pendingRecovery.ToArray())
        {
            using var calibrationExclusion = RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
            if (calibrationExclusion is null) continue;
            if (!IsMouseProduct(productId) || OwnsItsOwnMode(productId) || original >= DriverDeviceMode)
            {
                _modeStore!.Remove(productId);
                _pendingRecovery.Remove(productId);
                continue;
            }

            var current = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                continue;
            }

            if (current == DriverDeviceMode &&
                !await WriteModeAsync(productId, original, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            _modeStore!.Remove(productId);
            _pendingRecovery.Remove(productId);
            if (current == DriverDeviceMode)
            {
                _log?.Invoke(
                    $"1532:{productId:X4} recovered device mode 0x03 -> 0x{original:X2} after an unclean exit");
            }
        }
    }

    /// <summary>
    /// User-requested return to normal mode. The firmware takes the onboard
    /// mapping back, so the host stops translating this mouse's buttons.
    /// </summary>
    internal async Task<bool> RestoreNormalModeAsync(
        ushort productId,
        CancellationToken cancellationToken)
    {
        if (!IsMouseProduct(productId))
        {
            return false;
        }
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lifetime.IsCancellationRequested) return false;
            using var calibrationExclusion = RazerSurfaceCalibrationOperations.TryAcquireDeviceMode(productId);
            if (calibrationExclusion is null) return false;
            bool owned;
            lock (_gate)
            {
                owned = _originalModes.ContainsKey(productId);
                if (owned)
                {
                    _wanted.Remove(productId);
                    _restoreRequested.Add(productId);
                }
            }
            if (owned && _stopHost is not null) await _stopHost(productId, cancellationToken).ConfigureAwait(false);
            var current = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return false;
            }
            lock (_gate)
            {
                if (current == DriverDeviceMode && !_originalModes.ContainsKey(productId)) return false;
            }
            if (current != NormalDeviceMode &&
                !await WriteModeAsync(productId, NormalDeviceMode, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            lock (_gate)
            {
                _applied[productId] = false;
                _originalModes.Remove(productId);
                _activeStage.Remove(productId);
                _wanted.Remove(productId);
                _restoreRequested.Add(productId);
            }
            _modeStore?.Remove(productId);
            RazerDeviceModeOwnership.Release(productId);
            _log?.Invoke($"1532:{productId:X4} device mode 0x{current:X2} -> 0x00 on request");
            return true;
        }
        finally { _syncGate.Release(); }
    }

    /// <summary>
    /// Applies the default action of a private key that no macro claimed. Only the
    /// DPI family is reproduced: those are the keys the firmware stops handling in
    /// driver mode on every mouse that offers them.
    /// </summary>
    internal async Task<bool> HandleAsync(
        ushort productId,
        byte keyCode,
        CancellationToken cancellationToken)
    {
        if (_isDeviceIoPaused?.Invoke() == true)
        {
            return false;
        }
        if (keyCode is not (DpiStageUpKey or DpiStageDownKey or DpiCycleKey) ||
            !IsDriverMode(productId))
        {
            return false;
        }

        return await StepDpiStageAsync(
            productId, keyCode == DpiStageDownKey ? -1 : 1, wrap: true, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Applies a DPI action reassigned through the mapping table. The legacy and
    /// rzDevice30 stage commands are already owned here for the firmware DPI keys,
    /// so reassigned actions reuse them instead of requiring a catalog transaction
    /// that many older mice never declare.
    /// </summary>
    internal Task<bool> HandleDpiActionAsync(
        ushort productId,
        byte action,
        CancellationToken cancellationToken)
    {
        if (_isDeviceIoPaused?.Invoke() == true || !IsDriverMode(productId))
        {
            return Task.FromResult(false);
        }

        return action switch
        {
            0x01 => StepDpiStageAsync(productId, 1, wrap: false, cancellationToken),
            0x02 => StepDpiStageAsync(productId, -1, wrap: false, cancellationToken),
            0x06 => StepDpiStageAsync(productId, 1, wrap: true, cancellationToken),
            0x07 => StepDpiStageAsync(productId, -1, wrap: true, cancellationToken),
            _ => Task.FromResult(false),
        };
    }

    private async Task<bool> StepDpiStageAsync(
        ushort productId,
        int step,
        bool wrap,
        CancellationToken cancellationToken)
    {
        var table = await ReadStagesAsync(productId, cancellationToken).ConfigureAwait(false);
        if (table is null)
        {
            return false;
        }

        var active = table[1];
        byte cached;
        lock (_gate)
        {
            _activeStage.TryGetValue(productId, out cached);
        }
        if (cached != 0 && cached != active)
        {
            // The firmware moved the stage itself; stepping again would skip one.
            lock (_gate)
            {
                _activeStage[productId] = active;
            }
            return true;
        }

        if (NextStageByStep(table, step, wrap) is not { } nextStage || nextStage == active)
        {
            return false;
        }

        table[1] = nextStage;
        if (!await WriteStagesAsync(productId, table, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        lock (_gate)
        {
            _activeStage[productId] = nextStage;
        }
        return true;
    }

    /// <summary>
    /// Stage the default DPI key would move to, or null when the table cannot
    /// answer. Keys 32 and 33 step one stage; 82 cycles forward like the firmware.
    /// </summary>
    internal static byte? NextStage(byte[] table, byte keyCode)
    {
        var step = keyCode == DpiStageDownKey ? -1 : 1;
        return NextStageByStep(table, step, wrap: true);
    }

    private static byte? NextStageByStep(byte[] table, int step, bool wrap)
    {
        if (table.Length < 10)
        {
            return null;
        }

        var active = table[1];
        var count = table[2];
        if (count is < 1 or > 5 || table.Length < 3 + (count * 7))
        {
            return null;
        }

        var index = -1;
        for (var stage = 0; stage < count; stage++)
        {
            if (table[3 + (stage * 7)] == active)
            {
                index = stage;
                break;
            }
        }
        if (index < 0)
        {
            return null;
        }

        var next = wrap
            ? (((index + step) % count) + count) % count
            : Math.Clamp(index + step, 0, count - 1);
        return table[3 + (next * 7)];
    }

    private static bool UsesRzDevice30DpiStages(ushort productId) =>
        productId is 0x00E5 or 0x00E6;

    /// <summary>
    /// The Viper V4 Pro belongs to the rzDevice30 class-0B DPI family. Its
    /// response starts with [activeStage, count] and uses one-based stage ids;
    /// the write records are zero-based, matching the vendor task runner.
    /// </summary>
    internal static byte[]? ParseRzDevice30DpiStages(
        ReadOnlySpan<byte> response,
        byte storage = DpiStorage)
    {
        if (response.Length < RazerFeatureReport.ArgumentsOffset + 2)
        {
            return null;
        }

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        var count = arguments[1];
        var used = 2 + (count * 7);
        if (count is < 1 or > 5 || arguments.Length < used)
        {
            return null;
        }

        var table = new byte[used + 1];
        table[0] = storage;
        arguments[..used].CopyTo(table.AsSpan(1));
        return table;
    }

    internal static byte[]? BuildRzDevice30DpiStageWrite(byte[] table)
    {
        if (table.Length < 10)
        {
            return null;
        }

        var count = table[2];
        var used = 3 + (count * 7);
        if (count is < 1 or > 5 || table.Length < used)
        {
            return null;
        }

        var request = new byte[used - 1];
        request[0] = table[1];
        request[1] = count;
        for (var stage = 0; stage < count; stage++)
        {
            var source = 3 + (stage * 7);
            var destination = 2 + (stage * 7);
            var number = table[source];
            if (number == 0)
            {
                return null;
            }

            request[destination] = (byte)(number - 1);
            table.AsSpan(source + 1, 6).CopyTo(request.AsSpan(destination + 1, 6));
        }

        return request;
    }

    private async Task<byte?> ReadModeAsync(ushort productId, CancellationToken cancellationToken)
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(RazerVendorId, productId);
        (bool Protocol25, byte Transaction)? cached = null;
        lock (_gate)
        {
            if (_modeFrames.TryGetValue(productId, out var known))
            {
                cached = known;
            }
        }

        var declared = DeclaredModeTransaction(definition);
        foreach (var frame in DeviceModeProbes(declared, cached))
        {
            byte[]? response;
            try
            {
                response = await ReadModeCoreAsync(
                        productId, frame, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            if (!TryParseDeviceMode(response, out var mode))
            {
                continue;
            }

            lock (_gate)
            {
                _modeFrames[productId] = frame;
                _unreadableModes.Remove(productId);
            }
            return mode;
        }

        bool firstFailure;
        lock (_gate)
        {
            firstFailure = _unreadableModes.Add(productId);
        }
        if (firstFailure)
        {
            _log?.Invoke($"1532:{productId:X4} device mode unreadable; private-key arming will retry");
        }
        return null;
    }

    private static byte DeclaredModeTransaction(RazerHidDeviceDefinition? definition)
    {
        if (definition is null) return DefaultModeTransaction;
        if (definition.Transactions.TryGetValue("razer_chroma_standard_set_device_mode", out var transaction) ||
            definition.Transactions.TryGetValue("razer_chroma_standard_get_device_mode", out transaction))
        {
            return transaction;
        }
        return DefaultModeTransaction;
    }

    private async Task<bool> WriteModeAsync(
        ushort productId,
        byte mode,
        CancellationToken cancellationToken)
    {
        if (await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false) is not { } current)
        {
            return false;
        }

        if (current == mode)
        {
            return true;
        }

        (bool Protocol25, byte Transaction) frame;
        lock (_gate)
        {
            frame = _modeFrames[productId];
        }
        await SendModeAsync(productId, frame, mode, cancellationToken)
            .ConfigureAwait(false);

        var readback = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
        if (readback == mode)
        {
            return true;
        }

        // A frame the device answered for the read can still be the wrong write
        // pair; retry once with the dialect the read-back identified.
        bool retry;
        lock (_gate)
        {
            retry = _modeFrames.TryGetValue(productId, out var identified) &&
                identified != frame;
            if (retry)
            {
                frame = identified;
            }
        }
        if (retry)
        {
            await SendModeAsync(productId, frame, mode, cancellationToken)
                .ConfigureAwait(false);
            readback = await ReadModeAsync(productId, cancellationToken).ConfigureAwait(false);
            if (readback == mode)
            {
                return true;
            }
        }

        _log?.Invoke(
            $"1532:{productId:X4} device mode is " +
            $"{(readback is { } answered ? $"0x{answered:X2}" : "unknown")}, expected 0x{mode:X2}");
        return false;
    }

    private async Task<byte[]?> ReadModeCoreAsync(
        ushort productId,
        (bool Protocol25, byte Transaction) frame,
        CancellationToken cancellationToken)
    {
        var report = RazerHidStandardProtocol.GetDeviceMode(frame.Transaction, frame.Protocol25).Report;
        return await ExchangeAsync(
                productId,
                report[6],
                report[7],
                report[8],
                report.AsMemory(RazerFeatureReport.ArgumentsOffset, report[6]),
                cancellationToken,
                report[2])
            .ConfigureAwait(false);
    }

    private async Task SendModeAsync(
        ushort productId,
        (bool Protocol25, byte Transaction) frame,
        byte mode,
        CancellationToken cancellationToken)
    {
        var report = RazerHidStandardProtocol.SetDeviceMode(frame.Transaction, mode, frame.Protocol25).Report;
        // Synapse treats a driver-mode timeout as success; the caller's read-back decides.
        try
        {
            await ExchangeAsync(
                    productId,
                    report[6],
                    report[7],
                    report[8],
                    report.AsMemory(RazerFeatureReport.ArgumentsOffset, report[6]),
                    cancellationToken,
                    report[2])
                .ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
        }
    }

    internal static IEnumerable<(bool Protocol25, byte Transaction)> DeviceModeProbes(
        byte declared, (bool Protocol25, byte Transaction)? cached = null)
    {
        if (cached is { } known)
        {
            yield return known;
        }

        foreach (var protocol25 in new[] { false, true })
        {
            // 009C declares FF but the vendor's protocol-25 path uses rolling
            // transactions. A failed wildcard read must also try that path.
            foreach (var transaction in declared == 0xFF
                         ? new byte[] { declared, DefaultModeTransaction } : new[] { declared })
            {
                var frame = (protocol25, transaction);
                if (frame != cached) yield return frame;
            }
        }
    }

    private static bool TryParseDeviceMode(byte[]? response, out byte mode)
    {
        mode = 0;
        if (response is null)
        {
            return false;
        }

        try
        {
            mode = RazerHidStandardProtocol.ParseDeviceMode(response);
            return mode <= DriverDeviceMode;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private async Task<byte[]?> ReadStagesAsync(ushort productId, CancellationToken cancellationToken)
    {
        if (UsesRzDevice30DpiStages(productId))
        {
            var classDpiResponse = await ExchangeAsync(
                productId,
                RzDevice30DpiStageDataSize,
                0x0B,
                0x84,
                new byte[] { DpiStorage },
                cancellationToken).ConfigureAwait(false);
            return classDpiResponse is null ? null : ParseRzDevice30DpiStages(classDpiResponse);
        }

        var response = await ExchangeAsync(
            productId,
            0x50,
            0x04,
            0x86,
            new byte[] { DpiStorage },
            cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return null;
        }

        var count = response[11];
        var length = 3 + (count * 7);
        if (count is < 1 or > 5 || response[6] < length)
        {
            return null;
        }

        var table = new byte[length];
        Array.Copy(response, RazerFeatureReport.ArgumentsOffset, table, 0, length);
        return table;
    }

    private async Task<bool> WriteStagesAsync(
        ushort productId,
        byte[] table,
        CancellationToken cancellationToken)
    {
        if (UsesRzDevice30DpiStages(productId))
        {
            var request = BuildRzDevice30DpiStageWrite(table);
            if (request is null)
            {
                return false;
            }

            return await ExchangeAsync(
                productId,
                checked((byte)request.Length),
                0x0B,
                0x04,
                request,
                cancellationToken).ConfigureAwait(false) is not null;
        }

        return await ExchangeAsync(
            productId,
            checked((byte)table.Length),
            0x04,
            0x06,
            table,
            cancellationToken).ConfigureAwait(false) is not null;
    }

    private async Task<byte[]?> ExchangeAsync(
        ushort productId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken,
        byte? transactionId = null)
    {
        var paths = await ResolvePathsAsync(productId, cancellationToken).ConfigureAwait(false);
        foreach (var path in paths)
        {
            // Sampling owns this mouse's mode; do not fall through to another same-model mouse.
            if (RazerSurfaceCalibrationSession.IsActivePath(path)) return null;
            using var maintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(productId, path);
            if (maintenance is null) return null;
            try
            {
                var response = await _transport
                    .QueryAsync(path, transactionId ?? TransactionId, dataSize, commandClass, commandId,
                        arguments, DeviceWait, cancellationToken)
                    .ConfigureAwait(false);
                lock (_gate)
                {
                    _paths[productId] = path;
                }
                return response;
            }
            catch (Exception exception) when (
                exception is Win32Exception or IOException or InvalidOperationException or NotSupportedException)
            {
                // A collection that does not answer for this pid must not mask the
                // one that does; the path cache is rebuilt on the next call.
            }
        }

        lock (_gate)
        {
            _paths.Remove(productId);
        }
        return null;
    }

    private async Task<IReadOnlyList<string>> ResolvePathsAsync(
        ushort productId,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_paths.TryGetValue(productId, out var cached))
            {
                return [cached];
            }
        }

        var interfaces = await _findInterfaces(cancellationToken).ConfigureAwait(false);
        var candidates = interfaces
            .Where(item => item.ProductId == productId &&
                item.FeatureReportByteLength == RazerFeatureReport.Length &&
                item.Access == DeviceAccessState.Available)
            .ToArray();
        foreach (var candidate in candidates)
            RazerPeripheralFirmwareMaintenance.RegisterEndpoint(productId, candidate.DevicePath,
                string.IsNullOrWhiteSpace(candidate.PhysicalDeviceKey)
                    ? WindowsHidDiscovery.GetPhysicalDeviceKey(candidate.DevicePath) : candidate.PhysicalDeviceKey);
        // The ownership journal is keyed by PID. Never guess between same-model mice.
        if (candidates.Select(item => item.PhysicalDeviceKey)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1) return [];
        return candidates
            .OrderBy(item => item.UsagePage == 0x0001 && item.Usage == 0x0002 ? 0 : 1)
            .Select(item => item.DevicePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // Driver mode is a mouse contract. A keyboard's feature collection belongs to
    // Fn takeover and must not receive the mouse device-mode command.
    private static bool IsMouseProduct(ushort productId) =>
        RazerHidDeviceCatalog.BuiltIn.Find(RazerVendorId, productId)?.Category == DeviceCategory.Mouse ||
        RazerDeviceRegistry.BuiltIn.Find(RazerVendorId, productId)?.Category == DeviceCategory.Mouse;

    // The Viper V4 Pro loses the firmware's long-press power-off in driver mode.
    internal static bool RequiresFirmwareDpiPower(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x00E5;

    private static bool CanManageDriverMode(ushort productId) =>
        !RequiresFirmwareDpiPower(productId) && IsMouseProduct(productId) && !OwnsItsOwnMode(productId);

    // These declare set_device_mode, and RazerHidWorkspace keeps them in driver mode
    // for their link. Writing normal mode here would drop the 2.4 GHz connection.
    internal static bool OwnsItsOwnMode(ushort productId) =>
        RazerHidDeviceCatalog.BuiltIn.Find(RazerVendorId, productId) is { } definition &&
        definition.Transactions.ContainsKey("razer_chroma_standard_set_device_mode");
}
