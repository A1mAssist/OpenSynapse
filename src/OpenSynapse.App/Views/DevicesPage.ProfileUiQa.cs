#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal static FrameworkElement CreateDisplayColorPreview(MainViewModel model)
    {
        model.Display.SetColorCalibrationPreviewState();
        var page = new DevicesPage();
        page.Shutdown();
        var card = page.BladeInternalDisplayCard;
        page.BladeDevicePanel.Children.Remove(card);
        card.DataContext = model;
        App.DisablePreviewButtons(card);
        return new ScrollViewer { Content = new StackPanel
        {
            Padding = new Thickness(24), Spacing = 16,
            Children =
            {
                new TextBlock { Text = "Razer Blade 16 · Display",
                    Style = (Style)Application.Current.Resources["PageTitleStyle"] },
                card,
            },
        } };
    }

    internal static FrameworkElement CreateBladeFilterDriverPreview(MainViewModel model)
    {
        model.Blade.State._bladeProductId = 0x0233;
        model.Blade.SetFilterDriverMissing(true);
        var page = new DevicesPage();
        page.Shutdown();
        var card = page.BladeFilterDriverCard;
        page.BladeDevicePanel.Children.Remove(card);
        card.DataContext = model;
        App.DisablePreviewInputs(card);
        var expander = new Expander { Header = "Razer Blade 15 (2018)", Content = card, HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(expander, "BladeFnPreview");
        return new ScrollViewer { Content = new StackPanel { Padding = new Thickness(24), Children = { expander } } };
    }

    internal static async Task VerifyDeviceSectionsAsync(MainViewModel model)
    {
        var page = new DevicesPage { DataContext = model };
        var original = model.Profiles.Snapshot();
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args) =>
            page.OnViewModelPropertyChanged(args.PropertyName);
        model.Profiles.PropertyChanged += Changed;
        try
        {
            foreach (var (panel, control) in new[] { (page.RazerHidDevicePanel, page.HidDpiAutoApply),
                (page.RazerHidDevicePanel, page.HidDpiStagesAutoApply), (page.BlePanel, page.BleDpiAutoApply),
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

    internal static FrameworkElement CreateGroupedMousePreview(ushort productId = 0x00C5)
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, productId)!;
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn,
            DispatchProxy.Create<IRazerFeatureTransport, ProfilesPage.ProfileUiNoIo>());
        var connection = new RazerHidDeviceConnection(definition, "qa-only", "qa-only",
            RazerHidEndpointState.Resolved, RazerHidDeviceService.GetCapabilities(definition),
            RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var profile = new ProfileDefinition();
        if (productId == 0x00B8)
            profile.Devices[ProfileResolver.GetDeviceKey(connection.ToDescriptor())] = new DeviceProfileSettings
            { Viper = new MouseProfileSettings { BatteryChemistry = 1 } };
        var mouse = new RazerHidDeviceViewModel(service, connection, getActiveProfile: () => profile);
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
        var sections = new PageSections(panel, productId == 0x00B8 ? "DeviceGroupPower" : "DeviceGroupPerformance");
        sections.SetContext("qa-only");
        if (productId == 0x00B8)
        {
            var content = (StackPanel)page.PageScrollViewer.Content;
            var header = content.Children[0];
            var warning = content.Children[1];
            content.Children.Clear();
            content.Children.Add(header);
            content.Children.Add(warning);
            content.Children.Add(panel);
            content.DataContext = new { HasDeviceError = false, CanPairNewDevice = false, CanRefresh = false };
            page.DeviceEmptyHeader.Visibility = Visibility.Collapsed;
            page.DeviceHeader.Visibility = Visibility.Visible;
            page.DeviceHeader.DataContext = new RazerHidDeviceRowViewModel(connection);
            page.DeviceHeader.BindStatus(mouse, nameof(mouse.StatusText));
            page.Content = null;
            return page.PageScrollViewer;
        }
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = definition.DisplayName, Style = (Style)Application.Current.Resources["PageTitleStyle"] });
        root.Children.Add(panel);
        return new ScrollViewer { Content = root, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
#endif
