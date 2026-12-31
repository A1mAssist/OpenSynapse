using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly SemaphoreSlim _mouseModeSyncGate = new(1, 1);
    private readonly SemaphoreSlim _keypadKeymapPersistGate = new(1, 1);
    private volatile bool _profileMappingTransition;

    private void OnKeypadKeymapsChanged(
        RazerHidDeviceConnection connection,
        RazerKeypadKeymapSet keymaps)
    {
        void Persist() => _ = PersistActiveKeymapAsync(connection, keymaps);
        if (_dispatcherQueue is null || !_dispatcherQueue.TryEnqueue(Persist))
        {
            Persist();
        }
    }

    private async Task PersistActiveKeymapAsync(
        RazerHidDeviceConnection connection,
        RazerKeypadKeymapSet _)
    {
        await _keypadKeymapPersistGate.WaitAsync().ConfigureAwait(true);
        DeviceProfileSettings? settings = null;
        string? key = null;
        var created = false;
        try
        {
            if (_deviceService is null || _profileMappingTransition ||
                !CurrentConnections.Any(item => item.IsSameEndpoint(connection)))
            {
                return;
            }

            // Serialize snapshots as well as saves. A quick keymap switch followed by
            // a rename must not let the older snapshot overwrite the newer one.
            var keymaps = await _deviceService.GetKeypadKeymapSetAsync(connection).ConfigureAwait(true);
            var profile = GetDeviceProfileDefinition(connection);

            key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
            if (ProfileDeviceBindings.IsExcluded(profile, key))
            {
                return;
            }
            if (!profile.Devices.TryGetValue(key, out settings))
            {
                created = true;
                settings = new DeviceProfileSettings();
                profile.Devices[key] = settings;
            }
            var previousKeymaps = settings.Keyboard.Keymaps;
            var previousActive = settings.Keyboard.ActiveKeymapId;
            var previousMappings = settings.Keyboard.ButtonMappings;
            var hadGamepadExtra = settings.Extras.TryGetValue(RazerKeypadGamepadProfiles.SettingKey, out var previousGamepadExtra);
            var saved = false;
            try
            {
                RazerKeypadKeymapProfiles.WriteToSettings(settings, keymaps);
                saved = await _saveProfileAsync(CancellationToken.None).ConfigureAwait(true);
                if (!saved)
                {
                    _diagnosticLog.TryWrite("mapping", "keypad active keymap was not saved to the profile");
                }
            }
            finally
            {
                if (!saved)
                {
                    settings.Keyboard.Keymaps = previousKeymaps;
                    settings.Keyboard.ActiveKeymapId = previousActive;
                    settings.Keyboard.ButtonMappings = previousMappings;
                    if (hadGamepadExtra && previousGamepadExtra is not null)
                        settings.Extras[RazerKeypadGamepadProfiles.SettingKey] = previousGamepadExtra;
                    else
                        settings.Extras.Remove(RazerKeypadGamepadProfiles.SettingKey);
                    if (created && key is not null)
                    {
                        profile.Devices.Remove(key);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("mapping", $"keypad keymap persistence failed: {exception.Message}");
        }
        finally
        {
            _keypadKeymapPersistGate.Release();
        }
    }

    internal Task<bool> CaptureMappingProfileAsync(RazerHidDeviceConnection connection,
        string profileName, CancellationToken token, PowerSourceKind power, Action<RazerHidDeviceConnection> onUnconfirmed) =>
        _deviceService is null ? Task.FromResult(false) : RazerHidMappingProfileSnapshot.CaptureAsync(
            _getProfile(), profileName, connection, power,
            new RazerHidMappingTransport(_deviceService, connection), _saveProfileAsync, token,
            onUnconfirmed: onUnconfirmed,
            multipleKeyboards: connection.Definition.Category == DeviceCategory.Keyboard &&
                CurrentConnections.Any(other => other.IsReady && !other.IsSameEndpoint(connection) &&
                    RazerHidDeviceService.SupportsKeyboardMappingSlots(other)));

    internal async Task ApplyProfileMappingTransitionAsync(ProfileDocument previous,
        Func<RazerHidDeviceConnection, string> sourceProfileName,
        Func<Task> changeProfile, Func<Task> saveProfile, CancellationToken token)
    {
        if (_deviceService is null)
        {
            await changeProfile();
            await saveProfile();
            return;
        }
        await _mouseModeSyncGate.WaitAsync(token).ConfigureAwait(true);
        _profileMappingTransition = true;
        await using var mappings = new RazerSoftwareBindingProfileTransition(_deviceService);
        var connections = CurrentConnections.Where(device => !RazerPeripheralFirmwareMaintenance.IsMaintained(
            device.Definition.ProductId, device.InstanceId)).ToArray();
        List<IDisposable> maintenanceOperations = [];
        var sourceSlots = new Dictionary<RazerHidDeviceConnection, int?>();
        List<RazerHidDeviceConnection> unconfirmed = [];
        try
        {
            var power = _currentPowerSource();
            foreach (var device in connections)
            {
                maintenanceOperations.Add(RazerPeripheralFirmwareMaintenance.EnterOperation(
                    device.Definition.ProductId, device.InstanceId));
                var name = sourceProfileName(device);
                if (await CaptureMappingProfileAsync(device, name, token, power, unconfirmed.Add))
                    previous.Profiles[name] = _getProfile().Clone().Profiles[name];
                if (device.IsReady && RazerHidDeviceService.SupportsKeyboardMappingSlots(device))
                    sourceSlots[device] = ProfileResolver.Resolve(previous, device.ToDescriptor(), power, name)
                        .Keyboard.MappingOnboardProfileId;
            }
            // Drain outgoing host outputs before changing either the OBM table or its owner.
            await _privateKeyRuntime.SyncAsync([], token, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync);
            if (connections.Any(device => device.IsReady && _privateKeyRuntime.IsDriverMode(device.Definition.ProductId)))
                throw new IOException("Could not release the previous mouse mapping mode.");
            await changeProfile();
            var target = _getProfile();
            var outgoing = previous.Profiles[previous.ActiveProfileName];
            foreach (var device in unconfirmed)
                RazerHidMappingProfileSnapshot.ValidateUnconfirmedSlot(target, target.ActiveProfileName, device, power, outgoing);
            await mappings.ApplyAsync(outgoing, target,
                connections, power, token, sourceSlots);
            await SyncPrivateKeyDriverModeCoreAsync(token);
            foreach (var device in connections.Where(device => device.IsReady && device.Definition.Category == DeviceCategory.Mouse))
                ValidateMouseHostMapping(device.Definition.ProductId);
            token.ThrowIfCancellationRequested();
            await saveProfile();
            mappings.Commit();
            // Excluded keyboards won't pass through the hardware profile applier.
            await _deviceService.AnalogHosts.SyncAsync(connections, CancellationToken.None);
        }
        catch (Exception error)
        {
            List<Exception> errors = [error];
            try { await _privateKeyRuntime.SyncAsync([], CancellationToken.None, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync); }
            catch (Exception restoreError) { errors.Add(restoreError); }
            try { await mappings.DisposeAsync(); }
            catch (Exception restoreError) { errors.Add(restoreError); }
            if (errors.Count == 1 && error is OperationCanceledException) throw;
            throw new IOException(string.Join("; ", errors.Select(item => item.Message)),
                errors.Count == 1 ? error : new AggregateException(errors));
        }
        finally
        {
            foreach (var operation in maintenanceOperations.AsEnumerable().Reverse()) operation.Dispose();
            _profileMappingTransition = false;
            _mouseModeSyncGate.Release();
        }
    }
}
