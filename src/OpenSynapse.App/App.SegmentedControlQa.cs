#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private async Task VerifySegmentedSelectorsAsync(ScrollViewer scroll, string output)
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        var root = new StackPanel { Width = 378, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(24),
            Spacing = 14, Background = (Brush)Resources["CanvasBrush"] };
        var profiles = new ProfilesPage();
        var settings = new SettingsPage();
        var studio = new LightingStudioPage();
        var tabs = Mount(profiles, "ProfileTabs");
        Select(tabs, 1);
        Check(tabs.SelectedIndex == 1 && ((UIElement)profiles.FindName("RulesPanel")).Visibility == Visibility.Visible, "rules tab");
        profiles.ShowRules(false);
        Check(tabs.SelectedIndex == 0, "profile navigation");
        var theme = Mount(settings, "ThemeModePicker");
        Select(theme, (int)AppThemeMode.Dark);
        Check(theme.SelectedIndex == (int)AppThemeMode.Dark, "theme selection");
        var studioLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        studio.Loaded += (_, _) => studioLoaded.TrySetResult();
        var tools = Mount(studio, "ToolPicker");
        await studioLoaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var canvas = (StudioCanvas)studio.FindName("DeviceCanvas");
        Select(tools, 3);
        Check(canvas.Tool == StudioCanvasTool.Move, "studio move tool");
        tools.SelectedIndex = 1;
        Check(canvas.Tool == StudioCanvasTool.Pen, "studio shortcut");

        // Do not load DevicesPage itself: its polling and device owner require a live MainWindow.
        var devices = new DevicesPage();
        devices.Shutdown();
        var gear = Find(devices, "CoolingPadGear");
        using var pad = new RazerCoolingPadViewModel(_ => throw new InvalidOperationException("Unexpected device access"));
        gear.DataContext = pad;
        Check(!gear.IsEnabled && gear.SelectedIndex == pad.SelectedFixedModeIndex, $"offline preset: {gear.IsEnabled} {gear.SelectedIndex}");
        gear.IsEnabled = true;
        Check(gear.NavigateTo(global::Windows.System.VirtualKey.End) && gear.SelectedIndex == 1 &&
            Button(gear, 1).IsChecked == true && Button(gear, 2).IsChecked == false, "rejected preset");
        gear.IsEnabled = false;

        // Preview the same options together without detaching controls from their pages.
        Preview(tabs);
        var themePreview = Preview(theme);
        var toolPreview = Preview(tools);
        var power = new SegmentedControl { IsCompact = true, UseDropDownWhenNarrow = true,
            HorizontalAlignment = HorizontalAlignment.Left, SelectedIndex = 0,
            ItemsSource = AppStrings.Texts("BladeLightingPowerCurrent", "BladeLightingPowerPluggedIn",
                "BladeLightingPowerLowAdapter", "BladeLightingPowerBattery") };
        power.SetHeader(AppStrings.Text("BladePerformancePowerProfileLabel"));
        root.Children.Add(power);
        var gearPreview = Preview(gear);
        gearPreview.Width = 240;
        gearPreview.SetHeader(AppStrings.Text("CoolingPadFixedModeTitle"));
        scroll.Content = root;
        var speed = new SegmentedControl { DataContext = pad, HorizontalAlignment = HorizontalAlignment.Left };
        Localized.SetUid(speed, "CoolingPadStarlightSpeed");
        speed.SetBinding(SegmentedControl.ItemsSourceProperty, new Binding { Path = new PropertyPath(nameof(pad.StarlightSpeedOptions)) });
        speed.SetBinding(SegmentedControl.SelectedIndexProperty, new Binding
        {
            Path = new PropertyPath(nameof(pad.StarlightSpeedIndex)), Mode = BindingMode.TwoWay,
        });
        root.Children.Add(speed);
        var anc = new SegmentedControl { SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = AppStrings.Texts("BlackSharkAncOff", "BlackSharkAncOn", "BlackSharkAncAmbient") };
        Localized.SetUid(anc, "BlackSharkAncModeLabel");
        var group = new StackPanel();
        group.Children.Add(anc);
        root.Children.Add(group);
        var queue = new SettingApplyQueue();
        var lightingWrites = new List<int>();
        var audioWrites = new List<int>();
        int scope = 0;
        new PresetLightingEdit<RazerCoolingPadViewModel>(queue, () => pad,
            vm => { lightingWrites.Add(vm.StarlightSpeedIndex); return Task.CompletedTask; }, scope: _ => scope).Bind(speed);
        SettingAutoApply.Attach(group, queue, () => pad, () => () =>
        {
            audioWrites.Add(anc.SelectedIndex);
            return Task.FromResult<string?>(null);
        });
        await Task.Delay(200);
        Check(((Grid)gearPreview.FindName("Track")).Opacity < 1, "disabled style");
        pad.StarlightSpeedIndex = 0;
        pad.RefreshLocalization();
        anc.SelectedIndex = 1;
        await Task.Delay(180);
        Check(speed.SelectedIndex == 0 && lightingWrites.Count == 0 && audioWrites.Count == 0, "refresh caused writes");
        Select(speed, 1);
        scope++;
        await Task.Delay(160);
        Check(lightingWrites.Count == 0, "lighting profile changed before commit");
        Select(speed, 0);
        Select(speed, 2);
        Select(anc, 2);
        await Task.Delay(220);
        await queue.WhenIdle;
        Check(pad.StarlightSpeedIndex == 2 && lightingWrites is [2] && audioWrites is [2],
            $"commit: {pad.StarlightSpeedIndex}, lighting={string.Join(',', lightingWrites)}, audio={string.Join(',', audioWrites)}");
        foreach (var light in new[] { false, true })
        {
            themePreview.SelectedIndex = (int)(light ? AppThemeMode.Light : AppThemeMode.Dark);
            AppThemeService.SetTheme((AppThemeMode)themePreview.SelectedIndex);
            scroll.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            await Task.Delay(300);
            await CaptureElementAsync(root, Path.Combine(output, light ? "segments-light.png" : "segments-dark.png"),
                (int)root.ActualWidth, (int)root.ActualHeight);
        }
        root.Width = 800;
        root.UpdateLayout();
        var track = (Grid)power.FindName("Track");
        Check(track.Visibility == Visibility.Visible && track.ActualHeight > 0 && track.ActualHeight < 32 &&
            power.ActualWidth < 4 * Enumerable.Range(0, 4).Max(i => Button(power, i).ActualWidth), "compact power layout");
        Select(power, 2);
        power.MaxWidth = 140;
        root.UpdateLayout();
        Check(power.FindName("DropDown") is ComboBox { Visibility: Visibility.Visible, SelectedIndex: 2 }, "narrow power profile");
        power.ClearValue(FrameworkElement.MaxWidthProperty);
        root.UpdateLayout();
        Check(track.Visibility == Visibility.Visible && Button(power, 2).IsChecked == true, "restored power profile");
        toolPreview.MaxWidth = 100;
        root.UpdateLayout();
        Check(toolPreview.NavigateTo(global::Windows.System.VirtualKey.Down) && toolPreview.SelectedIndex == 3 &&
              Button(toolPreview, 3).IsTabStop && !Button(toolPreview, 1).IsTabStop, "two-row keyboard navigation");
        settings.Shutdown();
        studio.Shutdown();

        SegmentedControl Preview(SegmentedControl source)
        {
            var sample = new SegmentedControl { ItemsSource = source.ItemsSource, SelectedIndex = source.SelectedIndex,
                HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = source.IsEnabled };
            root.Children.Add(sample);
            return sample;
        }
        SegmentedControl Mount(UserControl page, string name)
        {
            scroll.Content = page;
            scroll.UpdateLayout();
            return Find(page, name);
        }
        static SegmentedControl Find(UserControl page, string name) =>
            ((FrameworkElement)page.Content).FindName(name) as SegmentedControl ?? throw new InvalidOperationException($"Missing selector: {name}");
        static RadioButton Button(SegmentedControl control, int index) =>
            (RadioButton)((Panel)control.FindName("Segments")).Children[index];
        static void Select(SegmentedControl control, int index)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(Button(control, index));
            Check(!string.IsNullOrEmpty(peer.GetName()), $"missing accessible name for {control.Name} {index}");
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
        }
    }
}
#endif
