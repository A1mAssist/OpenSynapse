using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly ConcurrentDictionary<string, byte> _driverModeChecked = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RazerMouseHostMappingSession> _mouseHostSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<ushort, string> _mouseHostErrors = [];
    private readonly ConcurrentDictionary<string, string> _mouseHostProfileIds = new(StringComparer.OrdinalIgnoreCase);
    internal Func<MacroInput, bool, bool, bool>? MouseHostInputHandler { get; set; }
    internal Func<ushort, string, CancellationToken, Task<Task?>>? MousePrivateReaderCompletion { get; set; }
    internal Func<bool, Task<bool>>? DeviceIoPauseChanged { get; set; }
    internal Func<bool, Task<bool>>? DeviceIoPauseAsyncHandler { get; set; }

    internal bool IsMouseHostInputOwned(MacroInput input) =>
        input.Kind == MacroInputKind.NagaSideButton && !string.IsNullOrWhiteSpace(input.InstanceId) &&
        _mouseHostSessions.TryGetValue(input.InstanceId, out var session) && session.IsRunning &&
        RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(session.ProductId) &&
        RazerNagaSideButtons.MatchesDevice(input.DeviceId, input.InstanceId, session.ProductId, input.InstanceId);

    private static bool IsHostMappableMouse(RazerHidDeviceConnection connection) =>
        connection.IsReady && connection.Definition.Category == DeviceCategory.Mouse &&
        RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is null;

    private static bool RequiresMouseHostMapping(MacroInput input, RazerHidDeviceConnection connection) =>
        IsHostMappableMouse(connection) &&
        // Not every host-mappable mouse may enter driver mode: the Viper V4 Pro
        // must keep the firmware's DPI/long-press power handling.
        RazerMouseHostMappingSession.IsEnabled(connection.Definition.ProductId) &&
        (input.Kind == MacroInputKind.NagaSideButton
            ? RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(connection.Definition.ProductId) &&
              RazerNagaSideButtons.MatchesDevice(input.DeviceId, input.InstanceId,
                  connection.Definition.ProductId, connection.InstanceId)
            : input.Kind == MacroInputKind.RazerKey && input.DeviceId == connection.Definition.ProductId &&
              (string.IsNullOrWhiteSpace(input.InstanceId) ||
               StringComparer.OrdinalIgnoreCase.Equals(input.InstanceId, connection.InstanceId)));

    // Wheel and ordinary button triggers carry their owner in the binding, not the input.
    internal static bool RequiresMouseHostMapping(
        MacroDefinition macro, MacroTrigger trigger, RazerHidDeviceConnection connection) =>
        RequiresMouseHostMapping(trigger.Input, connection) ||
        (trigger.HyperShiftLayer || RazerMouseHostMappingSession.RequiresTiltHost(connection.Definition.ProductId, trigger.Input)) &&
        (trigger.SoftwareBinding ??
         (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null)) is { } binding &&
        binding.ProductId == connection.Definition.ProductId &&
        IsHostMappableMouse(connection) &&
        RazerMouseHostMappingSession.IsEnabled(connection.Definition.ProductId) &&
        (string.IsNullOrWhiteSpace(binding.InstanceId) ||
         StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, connection.InstanceId));

    private async Task ValidateMouseHostPrerequisitesAsync(
        RazerHidDeviceConnection requested, CancellationToken cancellationToken)
    {
        var productId = requested.Definition.ProductId;
        var matches = CurrentConnections.Where(connection => connection.IsReady &&
            connection.Definition.ProductId == productId &&
            connection.Definition.Category == DeviceCategory.Mouse).ToArray();
        if (matches.Length != 1 ||
            !StringComparer.OrdinalIgnoreCase.Equals(matches[0].InstanceId, requested.InstanceId))
            throw new InvalidOperationException(AppStrings.Text("RazerMappingSoftwareInstanceUnavailable"));
        if (!RazerMouseHostMappingSession.IsEnabled(productId))
            throw new NotSupportedException(AppStrings.Text("RazerMappingSoftwareConnectionUnavailable"));
        if (_deviceService is null || MouseHostInputHandler is null || _privateKeyRuntime.IsNormalModeRestoreRequested(productId))
            throw new InvalidOperationException(AppStrings.Text("RazerMappingSoftwareRuntimeUnavailable"));
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe")))
            throw new IOException(AppStrings.Text("RazerMappingSoftwareRecoveryUnavailable"));
        if (string.IsNullOrWhiteSpace(matches[0].DevicePath) ||
            await RazerFilterEndpointDiscovery.DiscoverProduct710ForFeatureAsync(
                matches[0].DevicePath!, productId, cancellationToken).ConfigureAwait(false) is null)
            throw new IOException(AppStrings.Text("RazerMappingSoftwareFilterUnavailable"));
    }

    internal async Task EnsureMouseHostMappingAsync(ushort productId, CancellationToken cancellationToken)
    {
        await _mouseModeSyncGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (IsDeviceIoPaused) return;
            foreach (var pair in _mouseHostSessions.Where(pair => pair.Value.ProductId == productId))
                _mouseHostProfileIds.TryRemove(pair.Key, out _);
            await SyncPrivateKeyDriverModeCoreAsync(cancellationToken).ConfigureAwait(true);
            ValidateMouseHostMapping(productId);
        }
        finally { _mouseModeSyncGate.Release(); }
    }

    private void ValidateMouseHostMapping(ushort productId)
    {
        if (IsDeviceIoPaused) return;
        if (RazerMousePrivateKeyRuntime.OwnsItsOwnMode(productId) ||
            _privateKeyRuntime.IsNormalModeRestoreRequested(productId)) return;
        var connections = CurrentConnections.Where(connection => connection.Definition.ProductId == productId).ToArray();
        var required = connections.Any(connection =>
        {
            var profile = GetDeviceProfileDefinition(connection);
            return profile.Macros.Concat(profile.SystemMacros).Any(macro => macro.Enabled &&
                macro.AllTriggers.Any(trigger => RequiresMouseHostMapping(macro, trigger, connection)));
        });
        if (!required || _privateKeyRuntime.IsDriverMode(productId) &&
            connections.Any(connection => _mouseHostSessions.TryGetValue(connection.InstanceId, out var session) && session.IsRunning)) return;
        var name = CurrentConnections.FirstOrDefault(connection => connection.Definition.ProductId == productId)?.Definition.DisplayName
            ?? $"Razer {productId:X4}";
        throw new InvalidOperationException(AppStrings.FormatText("MouseHostMappingUnavailable", name,
            _mouseHostErrors.GetValueOrDefault(productId) ?? "The mouse did not enter driver mode or is controlled by another application."));
    }

    internal Task KeepAliveDriverModeAsync(CancellationToken cancellationToken) =>
        IsDeviceIoPaused ? Task.CompletedTask : SyncPrivateKeyDriverModeAsync(cancellationToken);

    private int _deviceIoPaused;
    internal bool IsDeviceIoPaused => Volatile.Read(ref _deviceIoPaused) != 0;
    private readonly SemaphoreSlim _deviceIoLifecycleGate = new(1, 1);

    /// <summary>
    /// Lock-screen and long idle periods must not keep a wireless mouse or the
    /// filter driver busy. Releasing every applied mode also disposes the host
    /// sessions, so no private HID read or injected mapping traffic remains.
    /// </summary>
    internal async Task PauseDeviceIoAsync(CancellationToken cancellationToken)
    {
        await _deviceIoLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        var pauseStarted = false;
        var pauseFinished = false;
        var cleanupSucceeded = true;
        try
        {
            if (Volatile.Read(ref _deviceIoPaused) != 0) return;
            Volatile.Write(ref _deviceIoPaused, 1);
            OnPropertyChanged(nameof(IsDeviceIoPaused));
            pauseStarted = true;
            _diagnosticLog.TryWrite("device-watch", "pausing Razer device I/O (session lock, display off or idle)");
            _deviceService?.SetHostMappingsPaused(true);
            try
            {
                if (DeviceIoPauseChanged is { } suspend) cleanupSucceeded &= await suspend(true).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                cleanupSucceeded = false;
                _diagnosticLog.TryWrite("device-watch", $"input suspend failed: {exception.Message}");
            }
            cleanupSucceeded &= await InvokeDeviceIoPauseAsyncHandlerAsync(true).ConfigureAwait(true);
            cleanupSucceeded &= await PauseLightingForDeviceIoAsync(cancellationToken).ConfigureAwait(true);
            cleanupSucceeded &= await PauseCommandDialForDeviceIoAsync(cancellationToken).ConfigureAwait(true);
            await _mouseModeSyncGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            try
            {
                try
                {
                    cleanupSucceeded &= await StopAllMouseHostMappingsAsync().ConfigureAwait(true);
                    if (_deviceService is not null)
                    {
                        cleanupSucceeded &= await _deviceService.PauseHostMappingsAsync(cancellationToken).ConfigureAwait(true);
                    }
                }
                catch (Exception exception) when (
                    exception is System.ComponentModel.Win32Exception or IOException or
                        InvalidOperationException or OperationCanceledException or NotSupportedException)
                {
                    cleanupSucceeded = false;
                    _diagnosticLog.TryWrite("device-watch", $"host mapping pause failed: {exception.Message}");
                }
                try
                {
                    await _privateKeyRuntime.SyncAsync(
                        [], cancellationToken, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync)
                        .ConfigureAwait(true);
                    var connectedMice = CurrentConnections
                        .Where(connection => connection.IsReady &&
                            connection.Definition.Category == DeviceCategory.Mouse)
                        .Select(connection => connection.Definition.ProductId)
                        .Distinct()
                        .ToArray();
                    cleanupSucceeded &= await _privateKeyRuntime
                        .SuspendConnectedMiceAsync(connectedMice, cancellationToken)
                        .ConfigureAwait(true);
                    if (_privateKeyRuntime.HasPendingModeRestore)
                    {
                        cleanupSucceeded = false;
                        _diagnosticLog.TryWrite(
                            "device-watch", "device mode restore incomplete; recovery ownership retained");
                    }
                }
                catch (Exception exception) when (
                    exception is System.ComponentModel.Win32Exception or IOException or
                        InvalidOperationException or OperationCanceledException or NotSupportedException)
                {
                    cleanupSucceeded = false;
                    _diagnosticLog.TryWrite("device-watch", $"pause failed: {exception.Message}");
                }
            }
            finally
            {
                _mouseModeSyncGate.Release();
            }
            pauseFinished = true;
        }
        finally
        {
            if (pauseStarted)
            {
                _diagnosticLog.TryWrite("device-watch", pauseFinished && cleanupSucceeded
                    ? "Razer device I/O pause cleanup completed"
                    : "Razer device I/O remains paused; cleanup incomplete (see preceding errors)");
            }
            _deviceIoLifecycleGate.Release();
        }
    }

    internal async Task ResumeDeviceIoAsync(
        CancellationToken cancellationToken,
        Func<bool>? canResume = null)
    {
        await _deviceIoLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (Volatile.Read(ref _deviceIoPaused) == 0) return;
            // A lock, display transition, or fresh idle sample can arrive while
            // waiting for an earlier pause to finish. Do not undo that newer
            // pause using a stale "active" decision from the caller.
            if (canResume?.Invoke() == false) return;
            Volatile.Write(ref _deviceIoPaused, 0);
            OnPropertyChanged(nameof(IsDeviceIoPaused));
            _diagnosticLog.TryWrite("device-watch", "resumed Razer device I/O");
            _deviceService?.SetHostMappingsPaused(false);
            InvalidateInitialLightingRestore();
            RearmSoftwareLighting();
            try
            {
                if (DeviceIoPauseChanged is { } resume) await resume(false).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("device-watch", $"input resume failed: {exception.Message}");
            }
            await InvokeDeviceIoPauseAsyncHandlerAsync(false).ConfigureAwait(true);
            if (_deviceService is not null)
            {
                await _deviceService.AnalogHosts.SyncAsync(CurrentConnections, cancellationToken);
                await _deviceService.RefreshHostKeyboardsAsync(CurrentConnections, ReportOperationError, cancellationToken);
            }
            await ResumeCommandDialAfterDeviceIoAsync(cancellationToken).ConfigureAwait(true);
            await _mouseModeSyncGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            try
            {
                if (!await _privateKeyRuntime.ResumePausedMiceAsync(cancellationToken).ConfigureAwait(true))
                    _diagnosticLog.TryWrite("device-watch", "mouse driver mode restore remains pending after resume");
                await SyncPrivateKeyDriverModeCoreAsync(cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                _mouseModeSyncGate.Release();
            }
        }
        finally
        {
            _deviceIoLifecycleGate.Release();
        }
    }

    private async Task<bool> InvokeDeviceIoPauseAsyncHandlerAsync(bool paused)
    {
        if (DeviceIoPauseAsyncHandler is not { } handler) return true;
        try
        {
            return await handler(paused).ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException or
                InvalidOperationException or OperationCanceledException)
        {
            _diagnosticLog.TryWrite(
                "device-watch",
                $"device I/O {(paused ? "suspend" : "resume")} handler failed: {exception.Message}");
            return false;
        }
    }

    private async Task<bool> PauseLightingForDeviceIoAsync(CancellationToken cancellationToken)
    {
        if (LightingHardwareControlPolicy.IsDisabled) return true;
        var succeeded = true;
        if (_mouseDockLighting is not null)
        {
            try
            {
                await _mouseDockLighting.SuspendAsync(null, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (
                exception is System.ComponentModel.Win32Exception or IOException or
                    InvalidOperationException or OperationCanceledException)
            {
                succeeded = false;
                _diagnosticLog.TryWrite("device-watch", $"dock lighting pause failed: {exception.Message}");
            }
        }
        try
        {
            await _softwareLightingOwner.StopAllAsync(
                cancellationToken, restore: false).ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException or
                InvalidOperationException or OperationCanceledException)
        {
            succeeded = false;
            _diagnosticLog.TryWrite("device-watch", $"software lighting pause failed: {exception.Message}");
        }
        if (SelectedDevice is { } selected)
        {
            try
            {
                await selected.StopLightingRuntimeAsync(cancellationToken, restore: false)
                    .ConfigureAwait(true);
            }
            catch (Exception exception) when (
                exception is System.ComponentModel.Win32Exception or IOException or
                    InvalidOperationException or OperationCanceledException)
            {
                succeeded = false;
                _diagnosticLog.TryWrite(
                    "device-watch", $"{selected.InstanceId}: lighting pause failed: {exception.Message}");
            }
        }
        return succeeded;
    }

    internal Task<bool> RestoreMouseNormalModeAsync(ushort productId, CancellationToken cancellationToken) =>
        _privateKeyRuntime.RestoreNormalModeAsync(productId, cancellationToken);

    internal bool TryHandleMousePrivateInput(MacroInput input, bool isDown)
    {
        if (IsDeviceIoPaused) return false;
        if (input.Kind != MacroInputKind.RazerKey || string.IsNullOrWhiteSpace(input.InstanceId) ||
            !_mouseHostSessions.TryGetValue(input.InstanceId, out var session)) return false;
        try { return session.TryProcessPrivateInput(input, isDown); }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("mouse-host-mapping", $"private input failed: {exception.Message}");
            _ = SyncPrivateKeyDriverModeAsync();
            return false;
        }
    }

    // Invoked under the private-key runtime's gate, before it writes driver mode.
    private async Task<bool> PrepareMouseHostMappingAsync(ushort productId, CancellationToken cancellationToken)
    {
        // A pause that won the race after the caller captured its wanted set
        // must not re-enter driver mode or start a host session.
        if (IsDeviceIoPaused) return false;
        var matches = CurrentConnections.Where(connection =>
            connection.Definition.Category == DeviceCategory.Mouse &&
            connection.Definition.ProductId == productId && connection.IsReady &&
            !string.IsNullOrWhiteSpace(connection.DevicePath)).ToArray();
        var name = matches.FirstOrDefault()?.Definition.DisplayName ?? $"Razer {productId:X4}";
        try
        {
            if (matches.Length != 1) throw new InvalidOperationException("A unique connected mouse instance is required.");
            if (!RazerMouseHostMappingSession.IsEnabled(productId))
                throw new NotSupportedException("Host mapping is not supported for this mouse; its onboard mappings remain active.");
            var nagaKeyboard = RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId);
            if (_deviceService is null || MouseHostInputHandler is null ||
                !nagaKeyboard && MousePrivateReaderCompletion is null)
                throw new InvalidOperationException("The mouse input handler is unavailable.");
            var connection = matches[0];
            Task? privateInputCompletion = MousePrivateReaderCompletion is { } getPrivateCompletion
                ? await getPrivateCompletion(productId, connection.InstanceId, cancellationToken).ConfigureAwait(false)
                : null;
            if (IsDeviceIoPaused) return false;
            if (!nagaKeyboard && (privateInputCompletion is null || privateInputCompletion.IsCompleted))
                throw new IOException("The private-key HID input channel for this mouse is unavailable.");
            if (nagaKeyboard && privateInputCompletion?.IsCompleted == true) privateInputCompletion = null;
            List<ButtonMappingProfile> profileMappings = [];
            string profileId = "";
            await RunOnDispatcherAsync(() =>
            {
                var document = GetDeviceProfileDocument(connection);
                profileId = document.ActiveProfileName;
                profileMappings = (ProfileResolver.Resolve(document, connection.ToDescriptor(), _currentPowerSource())
                    .Viper.ButtonMappings ?? []).Select(row => new ButtonMappingProfile
                    {
                        ButtonId = row.ButtonId, Mode = row.Mode, FunctionId = row.FunctionId,
                        FunctionData = row.FunctionData?.ToList(),
                    }).ToList();
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            if (IsDeviceIoPaused) return false;
            if (_mouseHostSessions.TryGetValue(connection.InstanceId, out var existing) &&
                _mouseHostProfileIds.GetValueOrDefault(connection.InstanceId) == profileId &&
                existing.Matches(connection.DevicePath!, profileMappings, privateInputCompletion)) return true;
            await StopMouseHostMappingAsync(productId, cancellationToken).ConfigureAwait(false);

            // Read the actual onboard table before taking it away from firmware.
            var ids = await _deviceService.GetMappingButtonIdsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0 || ids.Distinct().Count() != ids.Count)
                ids = await RazerMappingAssetService.Shared.GetFallbackButtonIdsAsync(
                    productId, RazerMappingDeviceKind.Mouse, cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0) throw new IOException("The mouse did not expose its button table.");
            var all = new Dictionary<(byte, byte), ButtonMappingProfile>();
            foreach (var button in ids.Distinct())
            {
                foreach (var mode in new byte[] { 0, 1 })
                {
                    var assignment = await _deviceService.GetButtonAssignmentAsync(connection, button, mode, cancellationToken)
                        .ConfigureAwait(false);
                    if (assignment.ButtonId != button || assignment.Mode != mode)
                        throw new IOException($"Unexpected assignment for mouse button 0x{button:X2}.");
                    all[(button, mode)] = new ButtonMappingProfile
                    {
                        ButtonId = button, Mode = mode, FunctionId = assignment.FunctionId,
                        FunctionData = assignment.Data.ToList(),
                    };
                }
            }
            if (IsDeviceIoPaused) return false;
            // The OBM readback includes pending edits that have not been persisted yet.
            (int X, int Y)? clutchRestore = null;
            var session = await RazerMouseHostMappingSession.StartAsync(
                connection.DevicePath!, productId, connection.InstanceId, all.Values.ToArray(), profileMappings, privateInputCompletion,
                (input, down, layer) => MouseHostInputHandler(input, down, layer),
                async (assignment, down, token) =>
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    token = timeout.Token;
                    var data = assignment.Data;
                    if (assignment.FunctionId == RazerHidMappingFunctions.Dpi && data.Count == 5 && data[0] == 5)
                    {
                        if (down)
                        {
                            clutchRestore = await _deviceService.GetDpiAsync(connection, token).ConfigureAwait(false);
                            await _deviceService.SetDpiAsync(connection, data[1] << 8 | data[2], data[3] << 8 | data[4], token).ConfigureAwait(false);
                        }
                        else if (clutchRestore is { } previous)
                        {
                            await _deviceService.SetDpiAsync(connection, previous.X, previous.Y, token).ConfigureAwait(false);
                            clutchRestore = null;
                        }
                        return;
                    }
                    if (assignment.FunctionId == RazerHidMappingFunctions.Profile)
                    {
                        if (!down) await _deviceService.HandleProfileAssignmentAsync(
                            connection, data, assignment.Mode == 1, token).ConfigureAwait(false);
                        return;
                    }
                    if (assignment.FunctionId == RazerHidMappingFunctions.RazerKey &&
                        data.Count == 1 && data[0] == 80)
                    {
                        if (!down) await _deviceService.HandleProfileButtonAsync(
                            connection, 80, assignment.Mode == 1, token).ConfigureAwait(false);
                        return;
                    }
                    if (!down) return;
                    if (assignment.FunctionId == RazerHidMappingFunctions.ScrollWheelMode ||
                        assignment.FunctionId == RazerHidMappingFunctions.RazerKey &&
                        data.Count == 1 && data[0] == 84)
                    {
                        var mode = await _deviceService.GetScrollModeAsync(connection, token).ConfigureAwait(false);
                        if (mode > 1) throw new NotSupportedException("Unknown scroll wheel mode.");
                        await _deviceService.SetScrollModeAsync(connection, (byte)(1 - mode), token).ConfigureAwait(false);
                        return;
                    }
                    if (assignment.FunctionId == RazerHidMappingFunctions.Dpi)
                    {
                        if (data.Count == 0) return;
                        await _privateKeyRuntime.HandleDpiActionAsync(productId, data[0], token)
                            .ConfigureAwait(false);
                    }
                    else await _privateKeyRuntime.HandleAsync(productId, data[0], token).ConfigureAwait(false);
                },
                message => _diagnosticLog.TryWrite("mouse-host-mapping", message), cancellationToken,
                keyboardFallback: _mappingInputFallback).ConfigureAwait(false);
            if (IsDeviceIoPaused)
            {
                try { await session.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    _diagnosticLog.TryWrite(
                        "mouse-host-mapping", $"paused startup cleanup failed: {exception.Message}");
                }
                return false;
            }
            _mouseHostSessions[connection.InstanceId] = session;
            _mouseHostProfileIds[connection.InstanceId] = profileId;
            _mouseHostErrors.TryRemove(productId, out _);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (_mouseHostErrors.GetValueOrDefault(productId) != exception.Message)
            {
                _mouseHostErrors[productId] = exception.Message;
                var assignmentDetails = exception.Data["MouseHostMappingAssignments"] is string details
                    ? $"; {details}" : string.Empty;
                _diagnosticLog.TryWrite("mouse-host-mapping", $"1532:{productId:X4}: {exception.Message}{assignmentDetails}");
                ReportOperationError(AppStrings.FormatText("MouseHostMappingUnavailable", name, exception.Message));
            }
            return false;
        }
    }

    private async Task StopMouseHostMappingAsync(ushort productId, CancellationToken cancellationToken)
    {
        foreach (var (instance, session) in _mouseHostSessions.Where(pair => pair.Value.ProductId == productId).ToArray())
        {
            if (!_mouseHostSessions.TryRemove(instance, out _)) continue;
            _mouseHostProfileIds.TryRemove(instance, out _);
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("mouse-host-mapping", $"stop failed: {exception.Message}");
            }
        }
    }

    private async Task<bool> StopAllMouseHostMappingsAsync()
    {
        var succeeded = true;
        foreach (var (instance, session) in _mouseHostSessions.ToArray())
        {
            if (!_mouseHostSessions.TryRemove(instance, out _)) continue;
            _mouseHostProfileIds.TryRemove(instance, out _);
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                succeeded = false;
                _diagnosticLog.TryWrite("mouse-host-mapping", $"pause stop failed: {exception.Message}");
            }
        }
        return succeeded;
    }

    private void PruneDriverModeChecked(IReadOnlyList<RazerHidDeviceConnection> connections)
    {
        var presentInstances = connections.Select(connection => connection.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var instanceId in _driverModeChecked.Keys)
            if (!presentInstances.Contains(instanceId)) _driverModeChecked.TryRemove(instanceId, out _);
    }
}
