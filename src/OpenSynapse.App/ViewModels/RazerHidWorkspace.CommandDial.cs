using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly object _commandDialHostGate = new();
    private readonly SemaphoreSlim _commandDialGate = new(1, 1);
    private RazerCommandDialRuntimeHost? _commandDialHost;

    internal RazerCommandDialRuntimeHost? CommandDialHost
    {
        get
        {
            if (_deviceService is null) return null;
            if (_commandDialHost is not null) return _commandDialHost;
            lock (_commandDialHostGate)
            {
                if (_commandDialHost is null)
                {
                    var host = new RazerCommandDialRuntimeHost(
                        message => _diagnosticLog.TryWrite("command-dial", message));
                    host.KnobPressed += OnCommandDialKnobPressed;
                    host.StateChanged += OnCommandDialStateChanged;
                    _commandDialHost = host;
                }
                return _commandDialHost;
            }
        }
    }

    internal async Task SyncCommandDialConnectionsAsync(
        IReadOnlyCollection<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken)
    {
        if (_commandDialHost is null) return;
        await _commandDialHost.PruneAsync(connections, cancellationToken)
            .ConfigureAwait(true);
    }

    private async Task DisposeCommandDialHostAsync()
    {
        RazerCommandDialRuntimeHost? host;
        lock (_commandDialHostGate)
        {
            host = _commandDialHost;
            _commandDialHost = null;
        }
        if (host is null) return;
        host.KnobPressed -= OnCommandDialKnobPressed;
        host.StateChanged -= OnCommandDialStateChanged;
        try
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "command-dial", $"shutdown failed: {exception.Message}");
        }
    }

    private async Task<bool> PauseCommandDialForDeviceIoAsync(CancellationToken cancellationToken)
    {
        var host = _commandDialHost;
        if (host is null) return true;
        try
        {
            await host.PauseAsync(cancellationToken).ConfigureAwait(true);
            return true;
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException or
                InvalidOperationException or OperationCanceledException)
        {
            _diagnosticLog.TryWrite(
                "command-dial", $"device I/O pause failed: {exception.Message}");
            return false;
        }
    }

    private async Task ResumeCommandDialAfterDeviceIoAsync(CancellationToken cancellationToken)
    {
        var host = _commandDialHost;
        if (host is null) return;
        try
        {
            await host.ResumeAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException or
                InvalidOperationException or OperationCanceledException)
        {
            _diagnosticLog.TryWrite(
                "command-dial", $"device I/O resume failed: {exception.Message}");
        }
    }

    private void OnCommandDialStateChanged(string instanceId)
    {
        try
        {
            _ = RunOnDispatcherAsync(() =>
            {
                if (SelectedDevice is { } device &&
                    StringComparer.OrdinalIgnoreCase.Equals(device.InstanceId, instanceId))
                {
                    device.ReloadCommandDialFromProfile();
                }
                return Task.CompletedTask;
            });
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "command-dial", $"UI refresh failed: {exception.Message}");
        }
    }

    private void OnCommandDialKnobPressed(string instanceId, bool reverse) =>
        _ = SwitchCommandDialModeByKnobAsync(instanceId, reverse);

    private async Task SwitchCommandDialModeByKnobAsync(
        string instanceId, bool reverse)
    {
        if (_deviceService is null || _commandDialHost is null || _profileMappingTransition)
            return;
        var connection = CurrentConnections.FirstOrDefault(candidate =>
            candidate.IsReady &&
            RazerCommandDialProfile.Supports(candidate.Definition.ProductId) &&
            StringComparer.OrdinalIgnoreCase.Equals(candidate.InstanceId, instanceId));
        if (connection is null) return;
        try
        {
            await _commandDialGate.WaitAsync().ConfigureAwait(true);
            try
            {
                var current = await LoadCommandDialSettingsAsync(
                    connection, CancellationToken.None).ConfigureAwait(true);
                var table = RazerKnobProtocol.GetModeTable(connection.Definition.ProductId);
                if (table is null) return;
                var configuration = await _deviceService.RunExclusiveAsync(
                    connection, async token =>
                {
                    var profileId = await _deviceService.ResolveActiveProfileIdAsync(
                        connection, token).ConfigureAwait(false);
                    return await _deviceService.GetKnobConfigurationAsync(
                        connection, profileId, RazerKnobProtocol.KnobId, token)
                        .ConfigureAwait(false);
                }, CancellationToken.None).ConfigureAwait(true);
                var nextUid = RazerCommandDialProfile.CycleActiveMode(
                    current, table, configuration.Stages, reverse);
                if (string.Equals(
                    nextUid, current.ActiveModeUid, StringComparison.OrdinalIgnoreCase))
                    return;
                var next = current.Clone();
                next.ActiveModeUid = nextUid;
                await PersistAndApplyCommandDialAsync(
                    connection, next, CancellationToken.None).ConfigureAwait(true);
            }
            finally
            {
                _commandDialGate.Release();
            }
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite(
                "command-dial", $"knob mode switch failed: {exception.Message}");
        }
    }

    internal async Task<RazerCommandDialSettings> LoadCommandDialSettingsAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = GetDeviceProfileDocument(connection);
        var descriptor = connection.ToDescriptor();
        var resolved = ProfileResolver.Resolve(
            document, descriptor, _currentPowerSource());
        var extras = ProfileResolver.ResolveDeviceExtras(
            document, descriptor, document.ActiveProfileName);
        if (!RazerCommandDialProfile.TryReadExtras(
                extras, connection.Definition.ProductId,
                (byte)(resolved.Keyboard.KnobMode ?? 0),
                out var settings, out var error) ||
            settings is null)
            throw new InvalidDataException(
                error ?? "Custom Command Dial settings are invalid.");
        return await Task.FromResult(settings).ConfigureAwait(false);
    }

    internal async Task SaveCommandDialSettingsAsync(
        RazerHidDeviceConnection connection,
        RazerCommandDialSettings settings,
        CancellationToken cancellationToken)
    {
        if (_deviceService is null ||
            !RazerCommandDialProfile.Supports(connection.Definition.ProductId))
            throw new NotSupportedException(
                "Custom Command Dial modes are enabled only for BlackWidow V4 Pro (028D).");
        var normalized = RazerCommandDialProfile.NormalizeAndValidate(
            settings, connection.Definition.ProductId);
        await _commandDialGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            await PersistAndApplyCommandDialAsync(
                connection, normalized, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _commandDialGate.Release();
        }
    }

    private async Task PersistAndApplyCommandDialAsync(
        RazerHidDeviceConnection connection,
        RazerCommandDialSettings normalized,
        CancellationToken cancellationToken)
    {
        var service = _deviceService ?? throw new InvalidOperationException(
            "RazerHid service is unavailable.");
        var productId = connection.Definition.ProductId;
        if (!RazerCommandDialProfile.Supports(productId))
            throw new NotSupportedException(
                "Custom Command Dial modes are enabled only for BlackWidow V4 Pro (028D).");
        var activeProfile = GetDeviceProfileDefinition(connection);
        var descriptor = connection.ToDescriptor();
        var deviceKey = ProfileResolver.GetDeviceKey(descriptor);
        var existed = activeProfile.Devices.TryGetValue(deviceKey, out var deviceSettings);
        if (!existed && ProfileDeviceBindings.IsExcluded(activeProfile, deviceKey))
        {
            return;
        }
        deviceSettings ??= new DeviceProfileSettings();
        var previousDialEntry = RazerCommandDialProfile.Capture(deviceSettings);
        var previousKnobMode = deviceSettings.Keyboard.KnobMode;
        RazerKnobConfiguration? configuration = null;
        RazerKnobStage previousStage = default;
        byte profileId = 0;
        var wroteHardware = false;
        try
        {
            await service.RunExclusiveAsync(connection, async token =>
            {
                profileId = await service.ResolveActiveProfileIdAsync(
                    connection, token).ConfigureAwait(false);
                configuration = await service.GetKnobConfigurationAsync(
                    connection, profileId, RazerKnobProtocol.KnobId, token)
                    .ConfigureAwait(false);
                var current = await service.GetKnobModeAsync(
                    connection, profileId, RazerKnobProtocol.KnobId, token)
                    .ConfigureAwait(false);
                var table = RazerKnobProtocol.GetModeTable(productId)
                    ?? throw new InvalidOperationException(
                        "This keyboard has no product-specific command-dial table.");
                var target = RazerCommandDialProfile.ResolveHardwareTarget(
                    configuration, table, normalized, current.Stage);
                if (SameKnobStage(current.Stage, target.Stage)) return;
                if (!connection.Capabilities.Contains(RazerHidBackendCapability.KnobWrite))
                    throw new NotSupportedException("This keyboard does not support knob writes.");
                previousStage = current.Stage;
                try
                {
                    await service.SetKnobModeAsync(
                        connection, profileId, RazerKnobProtocol.KnobId,
                        target.Stage, token).ConfigureAwait(false);
                    wroteHardware = true;
                    var applied = await service.GetKnobModeAsync(
                        connection, profileId, RazerKnobProtocol.KnobId, token)
                        .ConfigureAwait(false);
                    if (!SameKnobStage(applied.Stage, target.Stage))
                        throw new InvalidDataException(
                            "The Command Dial mode read-back did not match the requested stage.");
                }
                catch
                {
                    if (wroteHardware)
                    {
                        try
                        {
                            await service.SetKnobModeAsync(
                                connection, profileId, RazerKnobProtocol.KnobId,
                                previousStage, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception restore)
                        {
                            _diagnosticLog.TryWrite(
                                "command-dial",
                                $"stage rollback failed: {restore.Message}");
                        }
                    }
                    wroteHardware = false;
                    throw;
                }
                return;
            }, cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            throw;
        }

        _ = RazerCommandDialProfile.Write(deviceSettings, normalized, productId);
        if (RazerCommandDialProfile.TryParseBuiltInModeId(
                normalized.ActiveModeUid, out var activeBuiltIn))
            deviceSettings.Keyboard.KnobMode = activeBuiltIn;
        if (!existed) activeProfile.Devices[deviceKey] = deviceSettings;
        var saved = false;
        try
        {
            saved = await _saveProfileAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (InvalidDataException)
        {
            saved = false;
        }
        if (!saved)
        {
            RazerCommandDialProfile.Restore(deviceSettings, previousDialEntry);
            deviceSettings.Keyboard.KnobMode = previousKnobMode;
            if (!existed) activeProfile.Devices.Remove(deviceKey);
            if (wroteHardware)
            {
                try
                {
                    await service.RunExclusiveAsync(connection, token =>
                        service.SetKnobModeAsync(
                            connection, profileId, RazerKnobProtocol.KnobId,
                            previousStage, token), CancellationToken.None)
                        .ConfigureAwait(true);
                }
                catch (Exception restore)
                {
                    _diagnosticLog.TryWrite(
                        "command-dial", $"profile rollback failed: {restore.Message}");
                }
            }
            throw new IOException("The Command Dial profile could not be saved.");
        }

        if (_commandDialHost is not null)
        {
            try
            {
                await _commandDialHost.ConfigureAsync(
                    connection,
                    normalized,
                    configuration?.Stages ?? [],
                    ActiveCommandDialMacros(connection),
                    cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite(
                    "command-dial", $"runtime apply failed: {exception.Message}");
            }
        }
    }

    private IReadOnlyList<MacroDefinition> ActiveCommandDialMacros(RazerHidDeviceConnection connection)
    {
        var profile = GetDeviceProfileDefinition(connection);
        return profile.Macros.Concat(profile.SystemMacros)
            .Select(MacroDocumentService.Clone).ToArray();
    }

    private static bool SameKnobStage(RazerKnobStage left, RazerKnobStage right) =>
        left.Disabled == right.Disabled &&
        left.Stage == right.Stage &&
        left.ModeId == right.ModeId &&
        left.Red == right.Red &&
        left.Green == right.Green &&
        left.Blue == right.Blue;
}
