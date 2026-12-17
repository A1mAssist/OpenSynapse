namespace OpenSynapse.Windows.Devices;

internal static class WindowsBluetoothDiscovery
{
    internal static bool IsAwAudioDevice(RazerBleDevice device)
    {
        if (device.IsAudioWiseBle) return true;

        if (device.ProductId != 0)
        {
            return RazerAwBleHeadsetService.IsSupported(device.ProductId);
        }

        // Windows can omit the PnP PID. The shared GATT UUID alone cannot distinguish AW from AP.
        var name = device.Name.StartsWith("Razer ", StringComparison.OrdinalIgnoreCase)
            ? device.Name[6..] : device.Name;
        // Family names in the iOS BLEDeviceManifest omit the color/edition suffix.
        if (name.Equals("Kraken BT", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Kraken Kitty V2 BT", StringComparison.OrdinalIgnoreCase)) return true;
        return RazerAwBleDiscovery.IsKnownProductName(device.Name);
    }
}
