#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Displays;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal static FrameworkElement CreateDisplayColorPreview(MainViewModel model)
    {
        var state = Enum.TryParse<BladeDisplayColorState>(Environment.GetEnvironmentVariable("OPENSSYNAPSE_COLOR_PREVIEW_STATE"), out var requested)
            ? requested : BladeDisplayColorState.Ready;
        var profiles = state is BladeDisplayColorState.Ready or BladeDisplayColorState.HdrEnabled
            ? new DisplayColorProfile[] { new("portrait:0", "Display P3", true), new("portrait:3", "sRGB", true), new("icc:Custom.icm", "Custom", false) }
            : [];
        model.Display.SetColorPreviewSnapshot(new("preview", profiles, "portrait:3", state,
            state != BladeDisplayColorState.Unsupported, state is BladeDisplayColorState.ComponentMissing or BladeDisplayColorState.CalibrationMissing));
        var page = new DevicesPage { DataContext = model };
        page.Shutdown();
        var expander = page.BladeColorSettingsExpander;
        expander.Expanding -= page.BladeColorExpanding;
        page.BladeColorApplyButton.Click -= page.BladeColorApplyClick;
        page.BladeColorRefreshButton.Click -= page.BladeColorRefreshClick;
        page.BladeColorInstallButton.Click -= page.BladeColorInstallClick;
        page.BladeColorRestoreButton.Click -= page.BladeColorRestoreClick;
        page.BladeDisplaySettingsContent.Children.Remove(expander);
        expander.DataContext = model;
        return new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            Content = new StackPanel { Padding = new Thickness(24), Spacing = 16, MaxWidth = 560,
                HorizontalAlignment = HorizontalAlignment.Left,
                Children = { new TextBlock { Text = "Blade · Display", Style = (Style)Application.Current.Resources["PageTitleStyle"] }, expander } },
        };
    }
}
#endif
