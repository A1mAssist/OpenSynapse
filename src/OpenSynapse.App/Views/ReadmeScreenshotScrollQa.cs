#if DEBUG
using Microsoft.UI.Xaml;

namespace OpenSynapse.App.Views;

public sealed partial class OverviewPage
{
    internal void SetReadmeScreenshotScroll(double offset) =>
        PageScrollViewer.ChangeView(0, Math.Clamp(offset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
}

public sealed partial class DevicesPage
{
    internal void SelectReadmeScreenshotSection(string section)
    {
        InitializeDeviceSections();
        if (_deviceSections.TryGetValue(BladeDevicePanel, out var sections))
        {
            sections.Select(section);
        }
    }

    internal void SetReadmeScreenshotScroll(double offset) =>
        PageScrollViewer.ChangeView(0, Math.Clamp(offset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
}

public sealed partial class SettingsPage
{
    internal void SetReadmeScreenshotScroll(double offset) =>
        PageScrollViewer.ChangeView(0, Math.Clamp(offset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
}
#endif
