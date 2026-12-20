using System.Text.Json;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Saves one transport-keyed headset entry and restores the whole entry when the
/// write fails, so the in-memory profile never disagrees with the device rollback.
/// </summary>
internal static class HeadsetProfilePersistence
{
    public static async Task<bool> SaveAsync(
        ProfileDocument? document,
        Func<CancellationToken, Task<bool>>? save,
        string deviceKey,
        Action<HeadsetProfileSettings> mutate,
        CancellationToken cancellationToken)
    {
        if (document is null || save is null)
        {
            return true;
        }

        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var profile) &&
            ProfileDeviceBindings.IsExcluded(profile, deviceKey))
        {
            return false;
        }

        var profileName = document.ActiveProfileName;
        var created = !document.Devices.TryGetValue(deviceKey, out var device);
        device ??= new DeviceProfileSettings();
        device.Headset ??= new HeadsetProfileSettings();
        var previous = JsonSerializer.SerializeToNode(device);
        mutate(device.Headset);
        if (created)
        {
            document.Devices[deviceKey] = device;
        }

        try
        {
            if (await save(cancellationToken))
            {
                return true;
            }
        }
        catch
        {
            Restore();
            throw;
        }

        Restore();
        return false;

        void Restore()
        {
            // A save may normalize the catalog, or the user may switch profiles while it awaits I/O.
            var devices = document.Profiles.TryGetValue(profileName, out var profile)
                ? profile.Devices : document.Devices;
            if (created)
            {
                devices.Remove(deviceKey);
                return;
            }

            devices[deviceKey] =
                previous?.Deserialize<DeviceProfileSettings>() ?? new DeviceProfileSettings();
        }
    }
}
