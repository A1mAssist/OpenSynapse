#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal static async Task VerifyDeviceSectionsAsync(MainViewModel model)
    {
        var page = new DevicesPage { DataContext = model };
        var original = model.Profiles.Snapshot();
        page.ViperDevicePanel.Visibility = Visibility.Visible;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args) =>
            page.OnViewModelPropertyChanged(args.PropertyName);
        model.Profiles.PropertyChanged += Changed;
        try
        {
            foreach (var (panel, control) in new[] { (page.RazerHidDevicePanel, page.HidDpiAutoApply),
                (page.RazerHidDevicePanel, page.HidDpiStagesAutoApply), (page.ViperDevicePanel, page.ViperDpiAutoApply),
                (page.ViperDevicePanel, page.ViperDpiStagesAutoApply), (page.BlePanel, page.BleDpiAutoApply),
                (page.BlePanel, page.BleDpiStagesAutoApply) })
            {
                if (!panel.Children.OfType<FrameworkElement>().Any(card =>
                    card.Tag as string == "DeviceGroupDpi" && Contains(card, control)))
                    throw new InvalidOperationException($"{control.Name} is outside the DPI section.");
            }
            if (page.BladeBatteryCards.Tag as string != "DeviceGroupPower" ||
                page.ProfileShortcuts.Tag as string != "DeviceGroupKeys")
                throw new InvalidOperationException("Blade power or shortcut cards are in the wrong section.");

            await model.Profiles.RestoreLibraryAsync(OpenSynapse.Core.Profiles.ProfileDocument.CreateDefault(), default);
            if (page.ProfileContextCard.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Single-profile context card remained visible.");
            await model.Profiles.CreateLibraryProfileAsync("第二套配置", model.Profiles.ActiveProfileName, default);
            if (page.ProfileContextCard.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Adding a second profile did not show the context card.");
            await model.Profiles.RestoreLibraryAsync(OpenSynapse.Core.Profiles.ProfileDocument.CreateDefault(), default);
            if (page.ProfileContextCard.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Returning to one profile did not hide the context card.");
        }
        finally
        {
            model.Profiles.PropertyChanged -= Changed;
            await model.Profiles.RestoreLibraryAsync(original, default);
            page.Shutdown();
        }

        static bool Contains(FrameworkElement element, FrameworkElement target) => ReferenceEquals(element, target) ||
            (element is Panel panel && panel.Children.OfType<FrameworkElement>().Any(child => Contains(child, target))) ||
            (element is Border { Child: FrameworkElement child } && Contains(child, target));
    }

    internal static FrameworkElement CreateGroupedMousePreview()
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C5)!;
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn,
            DispatchProxy.Create<IRazerFeatureTransport, ProfilesPage.ProfileUiNoIo>());
        var mouse = new RazerHidDeviceViewModel(service, new RazerHidDeviceConnection(definition, "qa-only", "qa-only",
            RazerHidEndpointState.Resolved, RazerHidDeviceService.GetCapabilities(definition),
            RazerHidDeviceService.GetLightingZoneCapabilities(definition), null));
        for (byte index = 1; index <= 5; index++)
            mouse.DpiStages.Add(new RazerHidDpiStageRowViewModel(index, index * 400, index * 400, 0, true));
        mouse.ActiveDpiStage = 2;
        var page = new DevicesPage();
        page.Shutdown();
        var panel = page.RazerHidDevicePanel;
        ((StackPanel)page.PageScrollViewer.Content).Children.Remove(panel);
        panel.Visibility = Visibility.Visible;
        panel.DataContext = mouse;
        foreach (var card in panel.Children.OfType<FrameworkElement>()) App.DisablePreviewInputs(card);
        var sections = new PageSections(panel, "DeviceGroupPerformance");
        sections.SetContext("qa-only");
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = definition.DisplayName, Style = (Style)Application.Current.Resources["PageTitleStyle"] });
        root.Children.Add(panel);
        return new ScrollViewer { Content = root, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
#endif
