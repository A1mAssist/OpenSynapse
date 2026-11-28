#if DEBUG
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _navigationPaneQaWindow;

    private bool TryLaunchNavigationPaneQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA") is not ("1" or "startup" or "preexpanded")) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Navigation QA requires an isolated data instance.");
        _navigationPaneQaWindow = new MainWindow(AppBehaviorSettings.Load());
        _navigationPaneQaWindow.Activate();
        return true;
    }
}

public sealed partial class MainWindow
{
    // Load the production shell and resize handlers without discovery, hooks or hardware services.
    internal MainWindow(AppBehaviorSettings settings)
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA");
        var startup = mode is "startup" or "preexpanded";
        _viewModel = null!;
        _behaviorSettings = settings;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Navigation QA requires a UI dispatcher.");
        _syncingDeviceNavigation = true;
        InitializeComponent();
        InitializeNavigationPaneResize();
        Title = "OpenSynapse Navigation QA";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        LaunchVeil.Visibility = LaunchBackdrop.Visibility = LaunchContent.Visibility = Visibility.Collapsed;
        TitleBarLogo.Opacity = TitleBarTitleText.Opacity = TitleBarSubtitleText.Opacity = 1;
        RootNavigationView.IsPaneOpen = true;
        if (mode == "preexpanded") DevicesNavigationItem.IsExpanded = true;
        void PopulateDevices()
        {
            var items = new List<NavigationViewItem>();
            foreach (var name in new[] { "Blade 16 2025", "Viper V3 HyperSpeed", "Basilisk V3 Pro 35K Phantom Green Edition", "USB Sound Card" })
                items.Add(new NavigationViewItem
                {
                    Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Icon = new SymbolIcon(Symbol.AllApps),
                });
            SetDeviceNavigationItems(items);
        }
        if (!startup)
        {
            PopulateDevices();
            DevicesNavigationItem.IsExpanded = true;
            RootNavigationView.SelectedItem = DevicesNavigationItem.MenuItems[1];
        }
        var panel = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
        var selectedLabel = new TextBlock { Text = "Viper V3 HyperSpeed", FontSize = 28 };
        panel.Children.Add(selectedLabel);
        var groupState = new TextBlock();
        AutomationProperties.SetAutomationId(groupState, "NavigationQaGroupState");
        panel.Children.Add(groupState);
        void UpdateSelection()
        {
            selectedLabel.Text = (RootNavigationView.SelectedItem as NavigationViewItem)?.Content is TextBlock label
                ? label.Text : (RootNavigationView.SelectedItem as NavigationViewItem)?.Tag as string ?? "none";
            groupState.Text = $"Expanded={DevicesNavigationItem.IsExpanded}; " +
                $"FirstSelected={ReferenceEquals(RootNavigationView.SelectedItem, DevicesNavigationItem.MenuItems.FirstOrDefault())}";
        }
        RootNavigationView.SelectionChanged += (_, _) => UpdateSelection();
        DevicesNavigationItem.RegisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, (_, _) => UpdateSelection());
        UpdateSelection();
        var status = new TextBlock { Text = "READY" };
        AutomationProperties.SetAutomationId(status, "NavigationQaStatus");
        panel.Children.Add(status);
        void Resize(double width) => AppWindow.Resize(new global::Windows.Graphics.SizeInt32(
            (int)(width * RootLayout.XamlRoot.RasterizationScale), (int)(750 * RootLayout.XamlRoot.RasterizationScale)));
        void Add(string id, Action change, Func<bool> check)
        {
            var button = new Button { Content = id, Style = (Style)Application.Current.Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                change();
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(100);
                    if (check()) break;
                }
                status.Text = (check() ? "PASS " : "FAIL ") + id;
            };
            panel.Children.Add(button);
        }
        bool LabelsFit() => DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .Select(item => (TextBlock)item.Content).All(label => label.ActualWidth > 0 && !label.IsTextTrimmed);
        if (startup)
        {
            Add("DisconnectDevices", () => SetDeviceNavigationItems([]), () => DevicesNavigationItem.MenuItems.Count == 0);
            Add("ReconnectDevices", PopulateDevices, () => DevicesNavigationItem.MenuItems.Count == 4);
        }
        Add("AutoFit", UpdateNavigationPaneWidth, () => !settings.NavigationPaneWidthCustomized && LabelsFit() &&
            ToolTipService.GetToolTip(NavigationPaneResizer) is null);
        Add("LongerName", () =>
        {
            ((TextBlock)((NavigationViewItem)DevicesNavigationItem.MenuItems[2]).Content).Text =
                "Basilisk V3 Pro 35K - Xbox 25 Anniversary Edition";
            UpdateNavigationPaneWidth();
        }, () => LabelsFit() && !settings.NavigationPaneWidthCustomized);
        Add("Compact", () => Resize(850),
            () => RootNavigationView.DisplayMode == NavigationViewDisplayMode.Compact);
        Add("OpenCompact", () => RootNavigationView.IsPaneOpen = true,
            () => RootNavigationView.IsPaneOpen && !_navigationPaneTransitioning && LabelsFit());
        Add("Expanded", () => Resize(1280),
            () => RootNavigationView.DisplayMode == NavigationViewDisplayMode.Expanded);
        Add("Narrow", () => Resize(1040), () => RootNavigationView.OpenPaneLength < 360 && settings.NavigationPaneWidth == 360);
        Add("Wide", () => Resize(1280), () => RootNavigationView.OpenPaneLength == 360);
        Add("Collapse", () => RootNavigationView.IsPaneOpen = false, () => NavigationPaneResizer.Visibility == Visibility.Collapsed);
        Add("Expand", () => RootNavigationView.IsPaneOpen = true,
            () => NavigationPaneResizer.Visibility == Visibility.Visible && (settings.NavigationPaneWidthCustomized || LabelsFit()));
        Add("Reload", () =>
        {
            var saved = AppBehaviorSettings.Load();
            settings.NavigationPaneWidth = saved.NavigationPaneWidth;
            settings.NavigationPaneWidthCustomized = saved.NavigationPaneWidthCustomized;
            UpdateNavigationPaneWidth();
        }, () => RootNavigationView.OpenPaneLength == 360 && settings.NavigationPaneWidth == 360 && settings.NavigationPaneWidthCustomized);
        PageHost.Children.Add(panel);
        Localized.RefreshTree(RootLayout);
        RootLayout.Loaded += async (_, _) =>
        {
            Resize(1280);
            if (!startup) return;
            // Discovery fills the initially empty group after the shell has been laid out.
            await Task.Delay(500);
            PopulateDevices();
            UpdateNavigationPaneWidth();
            UpdateSelection();
            status.Text = "DEVICES READY";
        };
        Closed += (_, _) => _lifetime.Dispose();
    }
}
#endif
