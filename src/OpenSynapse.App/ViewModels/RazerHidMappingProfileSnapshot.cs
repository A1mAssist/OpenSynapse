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
        Func<CancellationToken, Task<bool>> saveProfile, CancellationToken token)
    {
        var productId = connection.Definition.ProductId;
        if (!connection.IsReady ||
            connection.Definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingRead) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingWrite) ||
            productId == 0x00B8 || RazerKeypadInputCatalog.UsesHostMapping(productId) ||
            RazerLegacyMouseMappingCatalog.Find(productId) is not null) return false;

        var descriptor = connection.ToDescriptor();
        var resolved = ProfileResolver.Resolve(DeviceProfileSelection.For(document, profileName), descriptor, power);
        var keyboard = connection.Definition.Category == DeviceCategory.Keyboard;
        var existing = keyboard ? resolved.Keyboard.ButtonMappings : resolved.Viper.ButtonMappings;
        var missing = Enumerable.Range(0, transport.SupportsHyperShift ? 2 : 1).Select(mode => (byte)mode)
            .Where(mode => existing?.Any(mapping => (mapping.Mode ?? 0) == mode) != true).ToArray();
        if (missing.Length == 0) return false;

        // Preserve the real assignments before another profile can overwrite an uninitialized table.
        var reader = new RazerHidMappingViewModel(transport, canWrite: false, productId: productId,
            deviceKind: keyboard ? RazerMappingDeviceKind.Keyboard : RazerMappingDeviceKind.Mouse);
        var snapshot = await reader.ReadProfileSnapshotAsync(missing, token).ConfigureAwait(true);
        var mappings = (existing ?? []).Select(mapping => mapping.Clone()).Concat(snapshot).ToList();
        var profile = document.Profiles[profileName];
        var powerSettings = power switch
        {
            PowerSourceKind.FullPowerAdapter => profile.PluggedIn,
            PowerSourceKind.LowPowerAdapter => profile.LowPowerAdapter,
            PowerSourceKind.Battery => profile.OnBattery,
            _ => null,
        };
        var powerMappings = keyboard ? powerSettings?.Keyboard.ButtonMappings : powerSettings?.Viper.ButtonMappings;
        var key = ProfileResolver.GetDeviceKey(descriptor);
        var hasDevice = profile.Devices.TryGetValue(key, out var settings);
        settings ??= new DeviceProfileSettings();
        // Complete an existing power override in place so it cannot shadow the snapshot.
        var targetKeyboard = powerMappings is not null ? powerSettings!.Keyboard : settings.Keyboard;
        var targetMouse = powerMappings is not null ? powerSettings!.Viper : settings.Viper;
        var previous = keyboard ? targetKeyboard.ButtonMappings : targetMouse.ButtonMappings;
        if (keyboard) targetKeyboard.ButtonMappings = mappings;
        else targetMouse.ButtonMappings = mappings;
        var created = powerMappings is null && !hasDevice;
        if (created) profile.Devices[key] = settings;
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
                if (keyboard) targetKeyboard.ButtonMappings = previous;
                else targetMouse.ButtonMappings = previous;
                if (created) profile.Devices.Remove(key);
            }
        }
    }
}
