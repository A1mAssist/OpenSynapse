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
        DisplayColorProfile[] profiles = state is BladeDisplayColorState.Ready or BladeDisplayColorState.HdrEnabled
            ? [new("portrait:0", "Display P3", true, "DisplayP3_CTR.icm"),
                new("portrait:3", "sRGB", true, "sRGB_CTR.icm"), new("portrait:4", "Native", true, "Native_CTR.icm"),
                new("icc:Custom.icm", "Custom", false, "Custom.icm")]
            : state == BladeDisplayColorState.ComponentMissing ? [new("icc:Custom.icm", "Custom", false, "Custom.icm")] : [];
        var current = state is BladeDisplayColorState.ComponentMissing or BladeDisplayColorState.NoProfiles
            ? "icc:Native_CTR.icm" : profiles.Length > 0 ? "portrait:3" : null;
        model.Display.SetColorPreviewSnapshot(new("preview", profiles, current, state,
            state != BladeDisplayColorState.Unsupported, state is BladeDisplayColorState.ComponentMissing or BladeDisplayColorState.CalibrationMissing));
        var page = new DevicesPage { DataContext = model };
        page.Shutdown();
        var expander = page.BladeColorSettingsExpander;
        expander.Expanding -= page.BladeColorExpanding;
        page.BladeColorApplyButton.Click -= page.BladeColorApplyClick;
        page.BladeColorRefreshButton.Click -= page.BladeColorRefreshClick;
        page.BladeColorInstallButton.Click -= page.BladeColorInstallClick;
        page.BladeColorRestoreButton.Click -= page.BladeColorRestoreClick;
        page.BladeColorManageButton.Click -= page.OpenWindowsColorManagementClick;
        page.BladeDisplaySettingsContent.Children.Remove(expander);
        expander.DataContext = model;
        expander.IsExpanded = true;
        if (current == "icc:Native_CTR.icm" && (model.Display.ColorProfileIndex != -1 ||
            model.Display.ShowCurrentColorProfile != (profiles.Length == 0) ||
            !model.Display.ColorCurrentProfileText.Contains("Native_CTR", StringComparison.Ordinal)))
            throw new InvalidOperationException("An unavailable factory profile must remain visible without selecting a replacement.");
        App.DisablePreviewButtons(expander);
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
