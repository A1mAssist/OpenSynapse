using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

internal static class DeviceDisplayNames
{
    private static readonly string[] ConnectionSuffixes =
        [" (Receiver)", " (Wired)", " (Wireless)", " (Bluetooth)", " (2.4 GHz)"];

    internal static string ProductName(string name, DeviceCategory category)
    {
        if (category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.Headset or
            DeviceCategory.Gamepad or DeviceCategory.Speaker or DeviceCategory.Microphone)) return name;

        // Raw connection names also identify sibling endpoints; only format them for display.
        foreach (var suffix in ConnectionSuffixes)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length];
        }
        return name;
    }
}
