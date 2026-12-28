#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    // Run after the first Blade layout in the isolated README shell, before opening any other section.
    internal async Task VerifyBladeSectionsQaAsync()
    {
        var sections = _deviceSections[BladeDevicePanel];
        if (!CanAutoApplyBlade || sections.Selected != nameof(DeviceGroupPerformance) || DeviceGroupPerformance.ActualHeight <= 0 ||
            DeviceGroupLighting is not null || DeviceGroupKeys is not null || DeviceGroupPower is not null ||
            DeviceGroupOther is not null || BladeThxAudio is not null || BladeColorControls is not null ||
            (AdvancedFeaturesPanel is not null) != Host.BehaviorSettings.AdvancedFeaturesEnabled)
            throw new InvalidOperationException("Blade cold layout did not isolate the performance controls.");
        BladePowerModes.VerifyDeferredRows();
        DevicePanelCacheQa.CheckEditor(BladeFixedRpmPanel, BladeFixedRpmControls);
        DevicePanelCacheQa.CheckEditor(BladeCustomPerformanceCard, BladeCustomPerformanceControls);
        DevicePanelCacheQa.CheckEditor(GpuModeCard, GpuModeControls);
        DevicePanelCacheQa.CheckEditor(RazerDriversCard, RazerDriversContent);
        RestoreScrollOffset(1);
        if (BladeDisplaySettingsContent is not { ActualHeight: > 0 } || BladeColorControls is not null)
            throw new InvalidOperationException("Restored scroll position did not realize display controls independently.");
        ScrollToTop();
        await DevicePanelCacheQa.VerifyAsync((StackPanel)PageScrollViewer.Content);
        var blade = ViewModel.Blade;
        var brightness = blade.BrightnessPercent;
        try
        {
            foreach (var (key, content) in new (string, Func<StackPanel?>)[] {
                (nameof(DeviceGroupPower), () => DeviceGroupPower), (nameof(DeviceGroupKeys), () => DeviceGroupKeys),
                (nameof(DeviceGroupOther), () => DeviceGroupOther), (nameof(DeviceGroupLighting), () => DeviceGroupLighting) })
            {
                sections.Select(key);
                UpdateLayout();
                await Task.Yield();
                if (sections.Selected != key || content() is not { ActualHeight: > 0 } panel || panel.DataContext != ViewModel)
                    throw new InvalidOperationException($"Blade section not bound or empty: {key}");
            }
            if (blade.CanSetLogo && (LogoModeCombo.SelectedIndex != blade.LogoIndex || LogoModeCombo.ActualWidth <= 0))
                throw new InvalidOperationException("Blade logo mode is hidden or out of sync.");
            if (blade.CanSetLogo) VerifyLogoPowerQa(blade);
            foreach (var flyout in new[] { PrimaryLightingColorFlyout, SecondaryLightingColorFlyout, TertiaryLightingColorFlyout })
            {
                var palette = ((StackPanel)flyout.Content).Children.OfType<ItemsControl>().Single();
                var swatch = (Button)palette.ItemTemplate.LoadContent();
                swatch.DataContext = LightingPaletteColors[0];
                if (!ReferenceEquals(swatch.Tag, LightingPaletteColors[0]) || swatch.Background != LightingPaletteColors[0].Brush)
                    throw new InvalidOperationException("Blade palette lost its color binding.");
            }
            var effect = _bladeEffect;
            var slider = BladeBrightnessSlider;
            sections.SetContext("qa-second-blade");
            if (sections.Selected != nameof(DeviceGroupPerformance)) throw new InvalidOperationException("Blade section leaked across devices.");
            blade.BrightnessPercent = brightness < 50 ? 75 : 25;
            sections.SetContext(_sectionContext);
            RefreshPowerModeLocalization();
            UpdateLayout();
            await Task.Yield();
            if (sections.Selected != nameof(DeviceGroupLighting) || slider != BladeBrightnessSlider || effect is null || effect != _bladeEffect ||
                slider.Value != blade.BrightnessPercent || LightingEffectCombo.SelectedIndex != blade.LightingModeIndex ||
                !BladeLightingPresets.Items.Cast<LightingPresetOption>().SequenceEqual(LightingPresetOptions) ||
                ChargeLimitCombo.SelectedIndex != blade.ChargeLimitIndex || TouchpadToggle.IsOn != blade.TouchpadEnabled ||
                ProfileShortcuts.Host != Host || BladeGamingModeCard.Visibility != blade.GamingModeVisibility)
                throw new InvalidOperationException("Blade navigation lost a binding, selection, or lighting editor.");
            sections.Select("DeviceGroupThx");
            if ((sections.Selected == "DeviceGroupThx") != (ViewModel.ThxAudio.DeviceCardVisibility == Visibility.Visible) ||
                (BladeThxAudio is not null) != (sections.Selected == "DeviceGroupThx"))
                throw new InvalidOperationException("Blade THX navigation disagrees with device capabilities.");
            RevealIntroductionAnchor(BladeIntroductionAnchor);
            await Task.Yield();
            if (sections.Selected != nameof(DeviceGroupPerformance)) throw new InvalidOperationException("Blade introduction is hidden.");
        }
        finally { blade.BrightnessPercent = brightness; sections.SetContext(_sectionContext); sections.Select(nameof(DeviceGroupPerformance)); }
    }

    private void VerifyLogoPowerQa(BladeWorkspace blade)
    {
        var original = blade.LogoPowerProfileIndex;
        var keyboard = blade.LightingPowerProfileIndex;
        var commits = 0;
        void Committed(object? sender, EventArgs args) => commits++;
        LogoPower.SelectionCommitted += Committed;
        try
        {
            DeviceGroupLighting.Width = 600;
            UpdateLayout();
            var track = (Grid)LogoPower.FindName("Track");
            if (track.Visibility != Visibility.Collapsed || LogoPower.FindName("DropDown") is not ComboBox { ActualWidth: > 0, IsEnabled: true } dropdown ||
                AutomationProperties.GetLabeledBy(dropdown) != LogoPowerLabel || Math.Abs(dropdown.ActualWidth - LogoModeCombo.ActualWidth) > 1)
                throw new InvalidOperationException("Narrow logo power did not switch to a labeled, full-column dropdown.");
            blade.LogoPowerProfileIndex = 2;
            blade.RefreshLocalization();
            UpdateLayout();
            if (commits != 0 || dropdown.SelectedIndex != 2 || !dropdown.Items.Cast<string>().SequenceEqual(blade.LogoPowerProfileOptions))
                throw new InvalidOperationException("Logo power readback or localization committed a change or lost the selection.");
            dropdown.SelectedIndex = 3;
            DeviceGroupLighting.Width = 2700;
            UpdateLayout();
            var panel = (Controls.SegmentPanel)LogoPower.FindName("Segments");
            if (commits != 1 || blade.LogoPowerProfileIndex != 3 || dropdown.Visibility != Visibility.Collapsed ||
                track.Visibility != Visibility.Visible || panel.Columns != 4 || ((RadioButton)panel.Children[3]).IsChecked != true)
                throw new InvalidOperationException("Wide logo power did not restore the selected capsule in one row.");
            ((RadioButton)panel.Children[1]).IsChecked = true;
            DeviceGroupLighting.Width = 600;
            UpdateLayout();
            if (commits != 2 || blade.LogoPowerProfileIndex != 1 || dropdown.Visibility != Visibility.Visible || dropdown.SelectedIndex != 1 ||
                blade.LightingPowerProfileIndex != keyboard || LogoModeCombo.SelectedIndex != blade.LogoIndex)
                throw new InvalidOperationException("Logo power resize changed the mode, keyboard profile or commit count.");
        }
        finally
        {
            LogoPower.SelectionCommitted -= Committed;
            blade.LogoPowerProfileIndex = original;
            DeviceGroupLighting.ClearValue(WidthProperty);
        }
    }

    internal (StackPanel Root, PageSections Sections, DevicePanelCache Cache) OpenPanelQa(string route)
    {
        var root = (StackPanel)EnsureDevicePanel(route);
        root.Visibility = Visibility.Visible;
        return (root, _deviceSections[root], _panelCache);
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
        page.InitializeDeviceSections();
        page.SelectDevice("razer-hid");
        var cards = page.RazerHidDevicePanel.Children.OfType<StackPanel>().Single(group => group.Children.Contains(page.KeyboardMappingOnboardCard));
        var onboardIndex = cards.Children.IndexOf(page.KeyboardMappingOnboardCard);
        var firmwareIndex = cards.Children.IndexOf(page.HidFirmwareCard);
        if (onboardIndex < 0 || firmwareIndex != onboardIndex + 1 || page.HidFirmwareCard.Child != page.HidPeripheralFirmwarePanel)
            throw new InvalidOperationException("The onboard profile card must appear before peripheral firmware.");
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
                if (!panel.Children.OfType<StackPanel>().SelectMany(group => group.Children).OfType<FrameworkElement>().Any(card =>
                    card.Tag as string == "DeviceGroupDpi" && Contains(card, control)))
                    throw new InvalidOperationException($"{control.Name} is outside the DPI section.");
            }
            if (!page.DeviceGroupPower.Children.Contains(page.BladeBatteryCards) || !page.DeviceGroupKeys.Children.Contains(page.ProfileShortcuts) ||
                page.BladeColorControls is null || page.CpuPowerEditor is null || page.CanAutoApplyBlade)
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
        var capabilities = new HashSet<RazerHidBackendCapability>(RazerHidDeviceService.GetCapabilities(definition));
        if (productId == 0x00B8) capabilities.Add(RazerHidBackendCapability.OnboardProfileRead);
        var connection = new RazerHidDeviceConnection(definition, "qa-only", "qa-only",
            RazerHidEndpointState.Resolved, capabilities,
            RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var profile = new ProfileDefinition();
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
        page.MoveFirmwareBelowOnboardProfiles(panel);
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
