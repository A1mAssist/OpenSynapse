using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

internal interface IHidDiscoveryCatalog
{
    HidControlTarget? FindControl(ushort vendorId, ushort productId);
    bool ShouldLogUnknown(ushort vendorId, string manufacturer, string product);
}

// Match the control collection, not just the product: another interface may be input-only.
internal readonly record struct HidControlTarget(
    string DisplayName, string ProtocolFamily, DeviceCategory Category,
    ushort UsagePage, ushort Usage, ushort FeatureReportLength)
{
    internal bool Matches(ushort usagePage, ushort usage, ushort featureReportLength) =>
        UsagePage == usagePage && Usage == usage && FeatureReportLength == featureReportLength;
}
