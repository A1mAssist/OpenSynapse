using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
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

    // A HyperShift binding on a plain mouse button carries no device id in its
    // input, so the binding records the owning mouse instead. The host session is
    // the only source of the layer state for mice without a private shift key.
    private static bool RequiresMouseHostMapping(
        MacroDefinition macro, MacroTrigger trigger, RazerHidDeviceConnection connection) =>
        RequiresMouseHostMapping(trigger.Input, connection) ||
        trigger.HyperShiftLayer &&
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
        if (_deviceService is null || MouseHostInputHandler is null)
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
        var required = _getActiveProfile().Macros.Concat(_getActiveProfile().SystemMacros).Any(macro => macro.Enabled &&
            macro.AllTriggers.Any(trigger => connections.Any(connection =>
                RequiresMouseHostMapping(macro, trigger, connection))));
        if (!required || _privateKeyRuntime.IsDriverMode(productId) &&
            connections.Any(connection => _mouseHostSessions.TryGetValue(connection.InstanceId, out var session) && session.IsRunning)) return;
        var name = CurrentConnections.FirstOrDefault(connection => connection.Definition.ProductId == productId)?.Definition.DisplayName
            ?? $"Razer {productId:X4}";
        throw new InvalidOperationException(AppStrings.FormatText("MouseHostMappingUnavailable", name,
            _mouseHostErrors.GetValueOrDefault(productId) ?? "The mouse did not enter driver mode or is controlled by another application."));
    }

    internal Task KeepAliveDriverModeAsync(CancellationToken cancellationToken) =>
        SyncPrivateKeyDriverModeAsync(cancellationToken);

    private int _deviceIoPaused;
    internal bool IsDeviceIoPaused => Volatile.Read(ref _deviceIoPaused) != 0;

    /// <summary>
    /// Lock-screen and long idle periods must not keep a wireless mouse or the
    /// filter driver busy. Releasing every applied mode also disposes the host
    /// sessions, so no private HID read or injected mapping traffic remains.
    /// </summary>
    internal async Task PauseDeviceIoAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _deviceIoPaused, 1) != 0) return;
        _diagnosticLog.TryWrite("device-watch", "paused Razer device I/O (session lock or idle)");
        try
        {
            await _privateKeyRuntime.SyncAsync(
                [], cancellationToken, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync).ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException or
                InvalidOperationException or OperationCanceledException)
        {
            _diagnosticLog.TryWrite("device-watch", $"pause failed: {exception.Message}");
        }
    }

    internal async Task ResumeDeviceIoAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _deviceIoPaused, 0) == 0) return;
        _diagnosticLog.TryWrite("device-watch", "resumed Razer device I/O");
        await SyncPrivateKeyDriverModeAsync(cancellationToken).ConfigureAwait(true);
    }

    internal Task<bool> RestoreMouseNormalModeAsync(ushort productId, CancellationToken cancellationToken) =>
        _privateKeyRuntime.RestoreNormalModeAsync(productId, cancellationToken);

    internal bool TryHandleMousePrivateInput(MacroInput input, bool isDown)
    {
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
            if (!nagaKeyboard && (privateInputCompletion is null || privateInputCompletion.IsCompleted))
                throw new IOException("The private-key HID input channel for this mouse is unavailable.");
            if (nagaKeyboard && privateInputCompletion?.IsCompleted == true) privateInputCompletion = null;
            List<ButtonMappingProfile> profileMappings = [];
            string profileId = "";
            await RunOnDispatcherAsync(() =>
            {
                profileId = _getProfile().ActiveProfileName;
                profileMappings = (ProfileResolver.Resolve(_getProfile(), connection.ToDescriptor(), _currentPowerSource())
                    .Viper.ButtonMappings ?? []).Select(row => new ButtonMappingProfile
                    {
                        ButtonId = row.ButtonId, Mode = row.Mode, FunctionId = row.FunctionId,
                        FunctionData = row.FunctionData?.ToList(),
                    }).ToList();
                return Task.CompletedTask;
            }).ConfigureAwait(false);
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
                    if (assignment.FunctionId == RazerHidMappingFunctions.Profile ||
                        assignment.FunctionId == RazerHidMappingFunctions.RazerKey && data[0] == 80)
                    {
                        if (!down) await _deviceService.HandleProfileButtonAsync(connection, 80, assignment.Mode == 1, token).ConfigureAwait(false);
                        return;
                    }
                    if (!down) return;
                    if (assignment.FunctionId == RazerHidMappingFunctions.ScrollWheelMode ||
                        assignment.FunctionId == RazerHidMappingFunctions.RazerKey && data[0] == 84)
                    {
                        var mode = await _deviceService.GetScrollModeAsync(connection, token).ConfigureAwait(false);
                        if (mode > 1) throw new NotSupportedException("Unknown scroll wheel mode.");
                        await _deviceService.SetScrollModeAsync(connection, (byte)(1 - mode), token).ConfigureAwait(false);
                        return;
                    }
                    if (assignment.FunctionId == RazerHidMappingFunctions.Dpi)
                    {
                        var stages = await _deviceService.GetDpiStagesAsync(connection, token).ConfigureAwait(false);
                        var index = stages.Stages.ToList().FindIndex(stage => stage.Number == stages.ActiveStage);
                        if (index < 0 || stages.Stages.Count == 0) throw new IOException("The active DPI stage is unavailable.");
                        var step = data[0] is 2 or 7 ? -1 : 1;
                        var next = data[0] is 6 or 7 ? (index + step + stages.Stages.Count) % stages.Stages.Count
                            : Math.Clamp(index + step, 0, stages.Stages.Count - 1);
                        await _deviceService.SetDpiStagesAsync(connection, stages with { ActiveStage = stages.Stages[next].Number }, token)
                            .ConfigureAwait(false);
                    }
                    else await _privateKeyRuntime.HandleAsync(productId, data[0], token).ConfigureAwait(false);
                },
                message => _diagnosticLog.TryWrite("mouse-host-mapping", message), cancellationToken).ConfigureAwait(false);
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
                _diagnosticLog.TryWrite("mouse-host-mapping", $"1532:{productId:X4}: {exception.Message}");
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

    private void PruneDriverModeChecked(IReadOnlyList<RazerHidDeviceConnection> connections)
    {
        var presentInstances = connections.Select(connection => connection.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var instanceId in _driverModeChecked.Keys)
            if (!presentInstances.Contains(instanceId)) _driverModeChecked.TryRemove(instanceId, out _);
    }
}
