using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.Profiles;

public static partial class ProfileResolver
{
    /// <summary>
    /// Returns the device-scoped Extras map for the profile currently being
    /// resolved. Extras is not part of the merged ResolvedProfile because it is
    /// an opaque per-device payload and must retain the exact saved values.
    /// </summary>
    public static IReadOnlyDictionary<string, DeviceSettingValue>? ResolveDeviceExtras(
        ProfileDocument document,
        DeviceDescriptor device,
        string? profileName = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(device);
        var selectedProfileName = profileName ?? document.ActiveProfileName;
        if (!document.Profiles.TryGetValue(selectedProfileName, out var active) || active is null)
        {
            return null;
        }
        return FindDeviceSettings(active.Devices, GetDeviceKey(device))?.Extras;
    }
}
