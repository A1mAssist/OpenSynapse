namespace OpenSynapse.Windows.Devices;

internal sealed class RazerHidDiscoveryCatalog(RazerDeviceRegistry registry) : IHidDiscoveryCatalog
{
    public HidControlTarget? FindControl(ushort vendorId, ushort productId)
    {
        if (registry.Find(vendorId, productId) is not { } device) return null;
        var collection = device.Collection;
        return new(device.DisplayName, device.ProtocolFamily, device.Category,
            collection.UsagePage, collection.Usage, collection.FeatureReportLength);
    }

    public bool ShouldLogUnknown(ushort vendorId, string manufacturer, string product) =>
        vendorId == 0x1532 || manufacturer.Contains("Razer", StringComparison.OrdinalIgnoreCase) ||
        product.Contains("Razer", StringComparison.OrdinalIgnoreCase);
}
