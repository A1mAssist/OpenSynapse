#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Devices;
namespace OpenSynapse.App;
public partial class App
{
    private Window? _profileUiPreview;
    private bool TryLaunchProfileUiPreview()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW"))) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Profile preview requires isolated storage.");
        _profileUiPreview = new Window { Title = "OpenSynapse · Profile UI preview" };
        _profileUiPreview.AppWindow.Move(new global::Windows.Graphics.PointInt32(100, 80));
        var width = int.TryParse(Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_WIDTH"), out var requestedWidth)
            ? Math.Clamp(requestedWidth, 800, 1800) : 1440;
        _profileUiPreview.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(width, 1050));
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") == "performance-overlay")
            _profileUiPreview.AppWindow.Show(false);
        else
            _profileUiPreview.Activate();
        LoadProfileUiPreview();
        return true;
    }
    private async void LoadProfileUiPreview()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") is "mapping" or "keyboard-mapping")
            {
                var mappingPreview = Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") == "keyboard-mapping"
                    ? await DevicesPage.CreateKeyboardMappingPreviewAsync()
                    : await DevicesPage.CreateMappingPagePreviewAsync();
                mappingPreview.RequestedTheme = ElementTheme.Dark;
                Localized.RefreshTree(mappingPreview);
                _profileUiPreview!.Content = new Border { Background = (Brush)Resources["CanvasBrush"], Child = mappingPreview };
                return;
            }
            var page = await ProfilesPage.CreateProfileQaAsync(
                liteMode: Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") != "profiles-full");
            var model = (MainViewModel)page.DataContext;
            FrameworkElement preview = page;
            switch (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW"))
            {
                case "performance-overlay":
                    preview = CreatePerformanceOverlayPreview(model);
                    break;
                case "power-modes":
                    var powerModes = new BladePowerModesPanel();
                    powerModes.InitializePreview();
                    preview = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(24), Children = { powerModes } } };
                    break;
                case "settings":
                case "settings-lite":
                    var settings = new SettingsPage { DataContext = page.DataContext };
                    if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") == "settings-lite")
                    {
                        ((FrameworkElement)settings.FindName("BladePerformanceCompatibilityCard")).Visibility = Visibility.Visible;
                        settings.SetLiteMode(true);
                    }
                    var root = (StackPanel)((ScrollViewer)settings.Content).Content;
                    var language = (ComboBox)settings.FindName("AppLanguageComboBox");
                    language.SelectedItem = language.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, "zh-CN"));
                    foreach (var card in root.Children.OfType<FrameworkElement>()) DisablePreviewInputs(card);
                    preview = settings;
                    break;
                case "mouse":
                    preview = DevicesPage.CreateGroupedMousePreview();
                    break;
                case "blade-fn-driver":
                    preview = DevicesPage.CreateBladeFilterDriverPreview(model);
                    break;
                case "display-color":
                case "blade-color":
                    preview = DevicesPage.CreateDisplayColorPreview(model);
                    break;
                case "mouse-power":
                    await RazerHidDeviceViewModel.VerifyBatteryCurveAsync();
                    preview = DevicesPage.CreateGroupedMousePreview(0x00B8);
                    break;
                case "macros":
                    preview = new MacrosPage { DataContext = model };
                    preview.Loaded += (_, _) => DisablePreviewButtons(preview, "MacroNewButton");
                    break;
                case "overview":
                    if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_OVERVIEW_EDIT") == "1") model.Home.BeginEdit();
                    preview = new OverviewPage { DataContext = model };
                    preview.Loaded += (_, _) => DisablePreviewButtons(preview, "HomeCancelLayoutButton");
                    break;
                case "diagnostics":
                    preview = new DiagnosticsPage { DataContext = model };
                    preview.Loaded += (_, _) => DisablePreviewButtons(preview);
                    break;
                case "help":
                    var help = new HelpPage { DataContext = new HelpViewModel() };
                    help.SetReturnToFeature(() => help.ShowHome());
                    help.OpenTopic("devices.mouse-calibration");
                    preview = help;
                    break;
                case "audio":
                case "audio-thx-repair":
                    var audio = new RazerHeadsetAudioViewModel(new RazerHeadsetAudioConnection(
                        "qa-audio", 0x0555, "BlackShark V2 Pro", 64, Transport: RazerHeadsetAudioTransport.Mxic64));
                    audio.SetAutoApplyPreviewState(new(new Version(1, 1), 75, false, 0, new byte[10], null, false, 65, null, null, null, null, []),
                        new(ThxAudioEndpoint.Headphones, true, true, "Custom", [new("Game Mode", "Game Mode"), new("Custom", "Custom")],
                            new[] { 31, 63, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 }.Select(hz => new ThxAudioBand(hz, 0)).ToArray(),
                            new Dictionary<string, IReadOnlyList<double>>(), new(true, 40), new(false, 25), true,
                            new(false, 30), new(false, 25), new(false, 30), new(false, 25), new(false, 30), new(false, 25)));
                    if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_PREVIEW") == "audio-thx-repair")
                        audio.VerifyThxRepairPreview();
                    var audioPanel = new HeadsetAudioPanel { DataContext = audio };
                    foreach (var card in ((StackPanel)audioPanel.Content).Children.OfType<FrameworkElement>()) DisablePreviewInputs(card);
                    preview = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(24), Spacing = 16,
                        Children = { new TextBlock { Text = "BlackShark V2 Pro", Style = (Style)Resources["PageTitleStyle"] }, audioPanel } } };
                    break;
            }
            preview.RequestedTheme = ElementTheme.Dark;
            Localized.RefreshTree(preview);
            _profileUiPreview!.Content = new Border { Background = (Brush)Resources["CanvasBrush"], Child = preview };
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_UI_CHECKS") is { Length: > 0 } output)
            {
                await ProfilesPage.VerifyProfileLibraryAsync((ViewModels.MainViewModel)page.DataContext);
                await VerifyPageSectionsAsync();
                await DevicesPage.VerifyDeviceSectionsAsync(model);
                VerifyMacroBindingTargets(model);
                await File.WriteAllTextAsync(output, "PASS: profile append/backup/restore/rename, capability-aware sections, DPI/Blade card placement, one/two/one-profile visibility and macro binding targets");
            }
        }
        catch (Exception error)
        {
            _profileUiPreview!.Content = new Microsoft.UI.Xaml.Controls.TextBlock { Text = error.ToString() };
        }
    }

    internal static void DisablePreviewButtons(DependencyObject element, params string[] allowed)
    {
        if (element is Button button && !allowed.Contains(Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button)))
            button.IsEnabled = false;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            DisablePreviewButtons(VisualTreeHelper.GetChild(element, index), allowed);
    }

    internal static void DisablePreviewInputs(FrameworkElement element)
    {
        if (element is ScrollViewer { Content: StackPanel tabs } &&
            tabs.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>().Any()) return;
        if (element is Control control) control.IsEnabled = false;
        else if (element is Panel panel)
            foreach (var child in panel.Children.OfType<FrameworkElement>()) DisablePreviewInputs(child);
        else if (element is Border { Child: FrameworkElement child }) DisablePreviewInputs(child);
    }

    private static void VerifyMacroBindingTargets(MainViewModel model)
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C5)!;
        RazerHidDeviceRowViewModel Mouse(string id) => new(new(definition, id, id, RazerHidEndpointState.Resolved,
            RazerHidDeviceService.GetCapabilities(definition), RazerHidDeviceService.GetLightingZoneCapabilities(definition), null));
        var first = Mouse("qa-macro-A");
        var second = Mouse("qa-macro-B");
        model.RazerHid.Devices.Add(first);
        model.RazerHid.Devices.Add(second);
        try
        {
            var page = new MacrosPage { DataContext = model };
            var binding = new OpenSynapse.Core.Macros.MacroSoftwareBinding { ProductId = 0x00C5, InstanceId = "QA-MACRO-A", Layer = 1, ButtonId = 5 };
            var result = page.FindMacroBindingTargets([binding, binding.Clone()]);
            if (result.Count != 1 || !ReferenceEquals(result[0].Device, first) || result[0].Binding.Layer != 1 || result[0].Binding.ButtonId != 5)
                throw new InvalidOperationException("Macro navigation lost the instance, layer or button, or repeated a target.");
            binding.InstanceId = null;
            if (page.FindMacroBindingTargets([binding]).Count != 2) throw new InvalidOperationException("Product-wide binding silently chose one physical device.");
            binding.ProductId = 0xFFFF;
            if (page.FindMacroBindingTargets([binding]).Count != 0) throw new InvalidOperationException("Offline binding targeted another device.");
        }
        finally { model.RazerHid.Devices.Remove(first); model.RazerHid.Devices.Remove(second); }
    }

    private static async Task VerifyPageSectionsAsync()
    {
        var performance = new Border { Tag = "DeviceGroupPerformance", Child = new TextBlock { Text = "DPI" } };
        var keys = new Border { Child = new TextBlock { Text = "Mapping" } };
        var container = new Grid { Tag = "DeviceGroupKeys" };
        container.Children.Add(keys);
        var root = new StackPanel();
        root.Children.Add(performance);
        root.Children.Add(container);
        var sections = new PageSections(root, "DeviceGroupPerformance");
        sections.SetContext("mouse-A");
        sections.Select("DeviceGroupKeys");
        sections.SetContext("mouse-B");
        if (sections.Selected != "DeviceGroupPerformance") throw new InvalidOperationException("New device reused another device's section.");
        sections.SetContext("mouse-A");
        if (sections.Selected != "DeviceGroupKeys") throw new InvalidOperationException("Device section was not remembered.");
        keys.Visibility = Visibility.Collapsed;
        await Task.Delay(50);
        if (sections.Selected != "DeviceGroupPerformance") throw new InvalidOperationException("Empty capability section remained selected.");
        keys.Visibility = Visibility.Visible;
        await Task.Delay(50);
        if (sections.Selected != "DeviceGroupKeys") throw new InvalidOperationException("Temporary capability refresh erased the user's section.");
        sections.Select("DeviceGroupKeys");
        if (sections.Selected != "DeviceGroupKeys" || !container.Children.Contains(keys) || performance.Child is not TextBlock { Text: "DPI" })
            throw new InvalidOperationException("Grouping lost the original controls or capability visibility.");
        sections.Reveal(performance);
        if (sections.Selected != "DeviceGroupPerformance")
            throw new InvalidOperationException("Introduction target remained hidden in another section.");
    }
}
#endif
