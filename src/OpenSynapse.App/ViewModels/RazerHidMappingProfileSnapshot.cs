using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal static class RazerHidMappingProfileSnapshot
{
    internal static async Task<bool> CaptureAsync(
        ProfileDocument document, string profileName, RazerHidDeviceConnection connection,
        PowerSourceKind power, IRazerMappingTransport transport,
        Func<CancellationToken, Task<bool>> saveProfile, CancellationToken token,
        bool multipleKeyboards = false)
    {
        var productId = connection.Definition.ProductId;
        if (!connection.IsReady ||
            connection.Definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingRead) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingWrite) ||
            productId == 0x00B8 || RazerKeypadInputCatalog.UsesHostMapping(productId) ||
            RazerLegacyMouseMappingCatalog.Find(productId) is not null) return false;

        var descriptor = connection.ToDescriptor();
        var key = ProfileResolver.GetDeviceKey(descriptor);
        if (document.Profiles.TryGetValue(profileName, out var excludedProfile) &&
            ProfileDeviceBindings.IsExcluded(excludedProfile, key))
        {
            return false;
        }
        var resolved = ProfileResolver.Resolve(DeviceProfileSelection.For(document, profileName), descriptor, power);
        var keyboard = connection.Definition.Category == DeviceCategory.Keyboard;
        var existing = keyboard ? resolved.Keyboard.ButtonMappings : resolved.Viper.ButtonMappings;
        var missing = Enumerable.Range(0, transport.SupportsHyperShift ? 2 : 1).Select(mode => (byte)mode)
            .Where(mode => existing?.Any(mapping => (mapping.Mode ?? 0) == mode) != true).ToArray();
        var savedKeyboardSlot = keyboard ? resolved.Keyboard.MappingOnboardProfileId : null;
        var needsKeyboardSlot = keyboard && transport.SupportsMappingProfileSlots && savedKeyboardSlot is null;
        if (missing.Length == 0 && !needsKeyboardSlot) return false;

        byte? activeKeyboardSlot = null;
        if (keyboard && transport.SupportsMappingProfileSlots)
        {
            activeKeyboardSlot = await transport.GetActiveMappingProfileIdAsync(token).ConfigureAwait(true);
            if (activeKeyboardSlot is not { } confirmed || confirmed == 0)
                throw new InvalidDataException("The active keyboard profile could not be confirmed before saving mappings.");
            if (missing.Length > 0 && savedKeyboardSlot is { } assignedSlot && assignedSlot != confirmed)
                throw new InvalidOperationException(
                    $"The keyboard is on onboard profile {confirmed}, but this profile is assigned to {assignedSlot}.");
        }

        IReadOnlyList<ButtonMappingProfile>? snapshot = null;
        if (missing.Length > 0)
        {
            // Preserve the real assignments before another profile can overwrite an uninitialized table.
            var reader = new RazerHidMappingViewModel(transport, canWrite: false, productId: productId,
                deviceKind: keyboard ? RazerMappingDeviceKind.Keyboard : RazerMappingDeviceKind.Mouse);
            async Task ReadAsync(CancellationToken ct) =>
                snapshot = await reader.ReadProfileSnapshotAsync(missing, ct).ConfigureAwait(true);
            if (activeKeyboardSlot is { } slot)
                await transport.RunInMappingProfileAsync(slot, ReadAsync, token).ConfigureAwait(true);
            else await ReadAsync(token).ConfigureAwait(true);
        }
        token.ThrowIfCancellationRequested();
        var profile = document.Profiles[profileName];
        var powerSettings = power switch
        {
            PowerSourceKind.FullPowerAdapter => profile.PluggedIn,
            PowerSourceKind.LowPowerAdapter => profile.LowPowerAdapter,
            PowerSourceKind.Battery => profile.OnBattery,
            _ => null,
        };
        var hasDevice = profile.Devices.TryGetValue(key, out var settings);
        if (multipleKeyboards && activeKeyboardSlot.HasValue && powerSettings?.Keyboard.ButtonMappings is not null)
            throw new InvalidOperationException(
                "A shared power override cannot be captured from multiple keyboards. Save the mappings with one keyboard connected.");

        // Never bind all connected keyboards to the first device's slot when a
        // legacy table is inherited. Each keyboard owns its own copy in that case.
        var isolateGlobal = multipleKeyboards && needsKeyboardSlot && settings?.Keyboard.ButtonMappings is null;
        Action restore;
        if (missing.Length > 0 || isolateGlobal)
        {
            settings ??= new DeviceProfileSettings();
            var mappings = (existing ?? []).Select(mapping => mapping.Clone()).Concat(snapshot ?? []).ToList();
            var powerMappings = keyboard ? powerSettings?.Keyboard.ButtonMappings : powerSettings?.Viper.ButtonMappings;
            // Complete an existing power override in place so it cannot shadow the snapshot.
            var created = powerMappings is null && !hasDevice;
            if (keyboard)
            {
                var target = powerMappings is not null ? powerSettings!.Keyboard : settings.Keyboard;
                var previousMappings = target.ButtonMappings;
                var previousSlot = target.MappingOnboardProfileId;
                target.ButtonMappings = mappings;
                if (activeKeyboardSlot is { } slot) target.MappingOnboardProfileId = slot;
                restore = () =>
                {
                    target.ButtonMappings = previousMappings;
                    target.MappingOnboardProfileId = previousSlot;
                    if (created) profile.Devices.Remove(key);
                };
            }
            else
            {
                var target = powerMappings is not null ? powerSettings!.Viper : settings.Viper;
                var previous = target.ButtonMappings;
                target.ButtonMappings = mappings;
                restore = () =>
                {
                    target.ButtonMappings = previous;
                    if (created) profile.Devices.Remove(key);
                };
            }
            if (created) profile.Devices[key] = settings;
        }
        else
        {
            // Legacy keyboard profiles already carry a complete table but no slot. Bind it
            // to the slot that is actually active before another profile can claim it.
            KeyboardProfileSettings target;
            if (powerSettings?.Keyboard.ButtonMappings is not null) target = powerSettings.Keyboard;
            else if (hasDevice && settings!.Keyboard.ButtonMappings is not null) target = settings.Keyboard;
            else target = profile.Global.Keyboard;
            if (target.ButtonMappings is null)
                throw new InvalidOperationException("The saved keyboard mappings could not be located in the profile.");
            var previousSlot = target.MappingOnboardProfileId;
            target.MappingOnboardProfileId = activeKeyboardSlot!.Value;
            restore = () => target.MappingOnboardProfileId = previousSlot;
        }

        var saved = false;
        try
        {
            saved = await saveProfile(token).ConfigureAwait(true);
            if (!saved) throw new IOException("The current button mappings could not be saved before switching profiles.");
            return true;
        }
        finally
        {
            if (!saved)
            {
                restore();
            }
        }
    }
}
