#if DEBUG
namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    internal void PrepareReadmeScreenshotDevices()
    {
        RefreshDeviceSelectorItems();
        RefreshDeviceOverviewVisibility();
    }

    internal bool ReadmeScreenshotDeviceImagesReady =>
        ConnectedDevices.All(row => row.ImageKey.ProductId == 0 || row.ProductImage is not null);

    internal string ReadmeScreenshotImageSummary =>
        string.Join('/', ConnectedDevices.Select(row => row.ProductImage is null ? "icon" : "art"));
}
#endif
