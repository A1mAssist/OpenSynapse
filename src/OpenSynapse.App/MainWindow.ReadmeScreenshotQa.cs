#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    // Builds the real shell and production pages without starting device services,
    // settings writes or the navigation-QA overlay.
    internal MainWindow(AppBehaviorSettings settings, MainViewModel model, bool readmeScreenshot)
    {
        if (!readmeScreenshot)
        {
            throw new ArgumentException("Use the documented QA constructor.", nameof(readmeScreenshot));
        }

        _viewModel = model;
        _behaviorSettings = settings;
        _dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("README screenshot QA requires a UI dispatcher.");
        _syncingDeviceNavigation = true;
        InitializeComponent();
        InitializeNavigationPaneResize();
        InitializeDeviceNavigationPointerDrag();
        Title = "OpenSynapse";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        LaunchVeil.Visibility = LaunchBackdrop.Visibility = LaunchContent.Visibility = Visibility.Collapsed;
        TitleBarLogo.Opacity = TitleBarTitleText.Opacity = TitleBarSubtitleText.Opacity = 1;
        RootNavigationView.IsPaneOpen = true;
        RootNavigationView.DataContext = _viewModel;
        _syncingDeviceNavigation = false;
        InitializePageHost();
        InitializeHome();
        RefreshDeviceNavigation();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Localized.RefreshTree(RootLayout);
        Closed += async (_, _) =>
        {
            await StopReadmeQaAsync();
            _lifetime.Dispose();
        };
    }

    private async Task StopReadmeQaAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _lifetime.Cancel();
        _devicesPage?.Shutdown();
        _settingsPage?.Shutdown();
        await _viewModel.DisposeAsync();
    }

    internal FrameworkElement ReadmeScreenshotRoot => RootLayout;

    internal string ReadmeScreenshotSettingsSummary =>
        _settingsPage?.ReadmeScreenshotLiteState ?? "none";

    internal void ApplyReadmeScreenshotAppearance()
    {
        WindowAppearance.Apply(this);
        ApplyDarkTheme();
        ApplyTitleBarColors();
        Localized.RefreshTree(RootLayout);
    }

    internal void AddReadmeScreenshotWindowChrome()
    {
        const string captionTag = "ReadmeScreenshotCaption";
        if (RootLayout.Children.OfType<Grid>().Any(child => (child.Tag as string) == captionTag))
        {
            return;
        }

        var caption = new Grid
        {
            Tag = captionTag,
            Width = 138,
            Height = 48,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        for (var index = 0; index < 3; index++)
        {
            caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            var glyph = index == 0 ? "\uE921" : index == 1 ? "\uE922" : "\uE8BB";
            var icon = new FontIcon
            {
                Glyph = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["IconFontFamily"],
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources["DataBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(icon, index);
            caption.Children.Add(icon);
        }
        Grid.SetRow(caption, 0);
        Canvas.SetZIndex(caption, 1);
        RootLayout.Children.Add(caption);
    }

    internal async Task NavigateReadmeScreenshotAsync(string page)
    {
        NavigationViewItem? item = page switch
        {
            "overview" => OverviewNavigationItem,
            "devices" => DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(candidate =>
                    candidate.Tag is ConnectedDeviceRowViewModel row &&
                    row.Source is DeviceRowViewModel device &&
                    DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)),
            "settings" => SettingsNavigationItem,
            _ => throw new ArgumentOutOfRangeException(nameof(page)),
        };
        if (page == "devices")
        {
            DevicesNavigationItem.IsExpanded = true;
        }
        if (item is null)
        {
            throw new InvalidOperationException("The README screenshot device navigation item is unavailable.");
        }

        await NavigateAsync(page, (item.Tag as ConnectedDeviceRowViewModel)?.Source);
        if (page == "overview" && OverviewLoadFailed)
            throw new InvalidOperationException("The overview failed to load; refusing to capture its error page.");
        for (var attempt = 0; attempt < 120; attempt++)
        {
            await Task.Delay(50);
            var ready = page switch
            {
                "overview" => _currentPage == "overview" && _overviewPage is not null,
                "devices" => _currentPage == "devices" && _devicesPage is not null &&
                    _displayedDeviceSource is DeviceRowViewModel row &&
                    DeviceProtocolFamilies.IsBlade(row.ProtocolFamily) &&
                    _devicesPage.CurrentDeviceRoute() == "blade",
                "settings" => _currentPage == "settings" && _settingsPage is not null &&
                    _settingsPage.ReadmeKeyboardGamepadReady,
                _ => false,
            };
            if (ready)
            {
                break;
            }
        }

        if (page == "settings" && _settingsPage is not null)
        {
            await _settingsPage.RefreshReadmeKeyboardGamepadAsync();
        }
        await Task.Delay(350);
        RootLayout.UpdateLayout();
    }

    internal void SelectReadmeDeviceSection(string section)
    {
        _devicesPage?.SelectReadmeScreenshotSection(section);
        RootLayout.UpdateLayout();
    }

    internal void SetReadmeScreenshotScroll(double offset)
    {
        if (_currentPage == "devices")
        {
            _devicesPage?.SetReadmeScreenshotScroll(offset);
        }
        else if (_currentPage == "settings")
        {
            _settingsPage?.SetReadmeScreenshotScroll(offset);
        }
        else if (_currentPage == "overview" && _overviewPage is Views.OverviewPage overview)
        {
            overview.SetReadmeScreenshotScroll(offset);
        }
        RootLayout.UpdateLayout();
    }
}
#endif
