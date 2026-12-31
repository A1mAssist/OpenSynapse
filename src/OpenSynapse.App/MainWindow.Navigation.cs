using System.Collections.Specialized;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using Windows.Graphics;
using Windows.UI;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private int _studioRefreshQueued;
    private bool _studioDevicesDirty;
    private string _studioDeviceSignature = string.Empty;
    private int _navigationRevision;
    private bool _navigationPending;

    internal void RequestProfileRulesNavigation() => RequestNavigation("rules");
    internal void RequestNavigation(string page) => RequestNavigation(page, null);
    internal void RequestDeviceNavigation(object source, OpenSynapse.Core.Macros.MacroSoftwareBinding? binding = null) =>
        RequestNavigation("devices", source, binding);

    internal void RequestExternalNavigation(string page) => RequestNavigation(page, null, activate: true);
    internal void RequestTrayDeviceNavigation(object source) => RequestNavigation("devices", source, activate: true);

    private void RequestNavigation(string page, object? source,
        OpenSynapse.Core.Macros.MacroSoftwareBinding? binding = null, bool activate = false)
    {
        void Open()
        {
            if (_lifetime.IsCancellationRequested) return;
            if (activate || !IsMainWindowVisible) RestoreAndActivate();
            _ = NavigateAsync(page, source, binding: binding);
        }
        if (_dispatcherQueue.HasThreadAccess) Open();
        else _dispatcherQueue.TryEnqueue(Open);
    }

    private void ApplyLiteMode()
    {
        var liteMode = _viewModel.IsLiteMode;
        var visiblePages = LiteModePolicy.VisibleNavigationPages(liteMode);
        OverviewNavigationItem.Visibility = visiblePages.Contains("overview")
            ? Visibility.Visible
            : Visibility.Collapsed;
        LightingStudioNavigationItem.Visibility = visiblePages.Contains("studio")
            ? Visibility.Visible
            : Visibility.Collapsed;
        LiteModeBadgeRun.Text = liteMode ? "  Lite" : string.Empty;
        _devicesPage?.SetLiteMode(liteMode);
        _settingsPage?.SetLiteMode(liteMode);
        if (!liteMode)
        {
            return;
        }

        SetNavigationSelection(DevicesNavigationItem);
    }

    private void OnOverviewDeviceRequested(object source) => RequestDeviceNavigation(source);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RefreshWorkspace.CanReadTelemetry) or nameof(RazerHidWorkspace.IsDeviceIoPaused))
        {
            if (_dispatcherQueue.HasThreadAccess) _devicesPage?.UpdateDevicePolling();
            else _dispatcherQueue.TryEnqueue(() => _devicesPage?.UpdateDevicePolling());
            return;
        }
        if (args.PropertyName == nameof(MainViewModel.IsBusy) && !_viewModel.IsBusy && _powerModeAgain)
            _dispatcherQueue.TryEnqueue(QueuePowerModeSync);
        if (sender == _viewModel.Blade && (string.IsNullOrEmpty(args.PropertyName) ||
            args.PropertyName is nameof(BladeWorkspace.CanWritePerformanceMode) or nameof(BladeWorkspace.BladeProductId)))
            RefreshBladePowerModes();
        if (args.PropertyName == nameof(MainViewModel.ConnectedDevices))
        {
            _dispatcherQueue.TryEnqueue(() => { RefreshDeviceNavigation(); CheckNewDeviceComponents(); });
            // Includes the final accessory snapshot and readiness changes on
            // existing rows, even when no HID collection event was raised.
            RequestStudioDeviceRefresh();
        }
        if (args.PropertyName == nameof(BladeWorkspace.BladeProductId))
        {
            UpdatePerformanceSamplingState();
        }
        _devicesPage?.ProfileShortcutsChanged(args.PropertyName);
        if (args.PropertyName == nameof(RazerHidWorkspace.CanScanHidCommands))
            _diagnosticsPage?.RefreshScanVisibility();
        _devicesPage?.OnViewModelPropertyChanged(args.PropertyName);
    }

    private void OnRazerHidDevicesChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        RequestStudioDeviceRefresh();

    /// <summary>
    /// Battery priming must not depend on the devices page being visible: an auto-start
    /// session stays in the tray, so the page never loads until the user opens the window.
    /// </summary>
    private void OnDeviceBatterySourcesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!_batteryPrimingEnabled || _lifetime.IsCancellationRequested)
        {
            return;
        }

        if (!_dispatcherQueue.HasThreadAccess)
        {
            if (!_dispatcherQueue.TryEnqueue(() => OnDeviceBatterySourcesChanged(sender, args)))
            {
                _diagnosticLog.TryWrite(
                    "battery",
                    "Battery priming was skipped because the dispatcher rejected the device change.");
            }
            return;
        }

        PrimeDeviceBatteries();
    }

    /// <summary>Coalesces device events into one Studio refresh on the dispatcher.</summary>
    private void RequestStudioDeviceRefresh()
    {
        if (Interlocked.Exchange(ref _studioRefreshQueued, 1) != 0) return;
        _dispatcherQueue.TryEnqueue(RefreshStudioDevicesIfCurrent);
    }

    private void RefreshStudioDevicesIfCurrent()
    {
        Interlocked.Exchange(ref _studioRefreshQueued, 0);
        if (_lifetime.IsCancellationRequested) return;
        var visible = _lightingStudioPage is { Visibility: Visibility.Visible } && IsMainWindowVisible;
        var studio = _lightingStudioPage?.ViewModel;
        if (!visible && studio?.HasProfileEffect != true && studio?.HasManualOutput != true)
        {
            // An idle editor can wait for navigation. Playback also runs in the tray.
            _studioDevicesDirty = true;
            return;
        }

        if (!UpdateStudioDeviceSignature()) return;
        if (studio?.HasProfileEffect == true) _viewModel.Refresh.RequestStudioRebind();
        else if (studio?.HasManualOutput == true) _ = RebindManualStudioLightingAsync(studio);
        else _ = LightingStudioPage.RefreshDevicesFromHostAsync();
    }

    private bool UpdateStudioDeviceSignature()
    {
        var signature = StudioDeviceSignature();
        if (!_studioDevicesDirty &&
            StringComparer.Ordinal.Equals(signature, _studioDeviceSignature)) return false;
        _studioDeviceSignature = signature;
        _studioDevicesDirty = false;
        return true;
    }

    /// <summary>Include readiness as well as identity for endpoints that finish probing later.</summary>
    private string StudioDeviceSignature() =>
        string.Join(
            "|",
            _viewModel.CurrentDeviceDescriptors
                .Where(device => device.Access == DeviceAccessState.Available)
                .OrderBy(device => device.ProductId)
                .ThenBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .Select(device => $"{device.ProductId:X4}:{device.Id}:{device.Capability}:{device.UsagePage}:{device.Usage}:{device.FeatureReportByteLength}")) +
        "#" + string.Join(
            "|",
            _viewModel.RazerHid.Devices
                .OrderBy(row => row.Connection.InstanceId, StringComparer.OrdinalIgnoreCase)
                .Select(row =>
                    $"{row.Connection.InstanceId}:{row.Connection.Definition.ProductId}:{row.Connection.EditionId}:" +
                    $"{row.Connection.Definition.MatrixDimensions?.Rows}x" +
                    $"{row.Connection.Definition.MatrixDimensions?.Columns}:{row.Connection.IsReady}")) +
        "#" + (_viewModel.RazerHid.ArgbConnection?.InstanceId ?? string.Empty) +
        "#" + string.Join("|", _viewModel.PackMice.Editors().Where(e => e.Session.Light is { Definition.Fps: > 0 })
            .Select(e => $"{e.Device.InstanceId}:{e.Session.Generation}")) +
        "#" + string.Join(
            "|",
            _viewModel.Accessories.ChromaDevices
                .OrderBy(row => row.Connection.DevicePath, StringComparer.OrdinalIgnoreCase)
                .Select(row => $"{row.Connection.DevicePath}:{row.Connection.ProductId}")) +
        "#" + string.Join("|", _viewModel.Accessories.KeyboardDevices.Select(row => row.Connection.DevicePath)) +
        "#" + _viewModel.Accessories.SelectedHeadsetAudioConnection?.DevicePath +
        ":" + _viewModel.Accessories.SelectedHeadsetAudioConnection?.HasControlInterface +
        "#" + _viewModel.CoolingPad.StudioSignature;

#if DEBUG
    /// <summary>Lets background UI QA open a page without synthesizing pointer input.</summary>
    private void StartPageIfRequested()
    {
        var page = Environment.GetEnvironmentVariable("OPENSSYNAPSE_START_PAGE");
        if (string.IsNullOrWhiteSpace(page)) return;
        if (int.TryParse(Environment.GetEnvironmentVariable("OPENSSYNAPSE_START_PAGE_DELAY_MS"), out var delay) &&
            delay > 0)
        {
            var timer = _dispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(delay);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Environment.SetEnvironmentVariable("OPENSSYNAPSE_START_PAGE_DELAY_MS", null);
                StartPageIfRequested();
            };
            timer.Start();
            return;
        }

        _ = NavigateAsync(page, topicId: Environment.GetEnvironmentVariable("OPENSSYNAPSE_HELP_TOPIC"));
    }
#endif

    private void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressDeviceNavigationInvoke || _syncingDeviceNavigation || PageHost is null ||
            args.SelectedItemContainer is not NavigationViewItem selected) return;
        if (selected.Tag is ConnectedDeviceRowViewModel row) _ = NavigateAsync("devices", row.Source);
        else if (selected.Tag is string page) _ = NavigateAsync(page);
    }

    private void SetNavigationSelection(NavigationViewItem? item)
    {
        if (ReferenceEquals(RootNavigationView.SelectedItem, item)) return;
        _syncingDeviceNavigation = true;
        try { RootNavigationView.SelectedItem = item; }
        finally { _syncingDeviceNavigation = false; }
    }

    private bool IsCurrentRequest(int revision) =>
        revision == _navigationRevision && !_lifetime.IsCancellationRequested;

    private async Task NavigateAsync(string destination, object? source = null, string? topicId = null,
        OpenSynapse.Core.Macros.MacroSoftwareBinding? binding = null, bool expand = true)
    {
        var page = destination switch
        {
            "overview" when _viewModel.IsLiteMode => "devices",
            "about" or "components" => "settings",
            "rules" => "profiles",
            _ => destination,
        };
        var item = RootNavigationView.MenuItems.Concat(RootNavigationView.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(candidate => candidate.Tag as string == page);
        if (item is null || _lifetime.IsCancellationRequested) return;
        var revision = ++_navigationRevision;
        _navigationPending = true;
        _deviceSelection?.Cancel();
        try
        {
            if (page == "devices")
            {
                if (source is not null && expand) _requestedDeviceKey = DeviceNavigationKey(source);
                source ??= DefaultNavigationDevice()?.Source;
                if (source is not null)
                {
                    item = FindDeviceNavigationItem(source);
                    if (item?.Tag is ConnectedDeviceRowViewModel current) source = current.Source;
                    else if (source is not PhilipsHueViewModel)
                    {
                        binding = null;
                        source = DefaultNavigationDevice()?.Source;
                    }
                    item ??= source is null ? DevicesNavigationItem : FindDeviceNavigationItem(source);
                }
                if (expand) DevicesNavigationItem.IsExpanded = DevicesNavigationItem.MenuItems.Count > 0;
            }
            SetNavigationSelection(item);
            // Let the native selection paint before a cold XAML tree takes over the UI thread.
            if (RootLayout.IsLoaded && IsMainWindowVisible && !_pageUseOrder.Contains(page))
                await WaitForNextRenderAsync();
            if (!IsCurrentRequest(revision)) return;

            var previous = _currentPage;
            var previousSource = _displayedDeviceSource;
            if (previous != page || !_pageUseOrder.Contains(page)) ShowPage(page);
            if (previous == "studio" && page != "studio") _lightingStudioPage?.OnNavigatedFrom();
            _settingsPage?.UpdateChromaRestStatusTimer(IsMainWindowVisible);
            if (page == "studio" && previous != page)
            {
                LightingStudioPage.OnNavigatedTo();
                // Do not consume a queued device change before the live output sees it.
                if (LightingStudioPage.ViewModel is { HasManualOutput: true } or { HasProfileEffect: true })
                    RequestStudioDeviceRefresh();
                else UpdateStudioDeviceSignature();
            }
            if (page == "devices")
            {
                var selection = SelectDeviceNavigationAsync(source, revision);
                if (!selection.IsCompleted) UpdatePerformanceSamplingState();
                await selection;
                if (!IsCurrentRequest(revision)) return;
            }
            UpdatePerformanceSamplingState();
            if (destination == "about") SettingsPage.ShowAbout();
            if (destination == "components") SettingsPage.ShowComponents();
            if (destination == "rules") ProfilesPage.ShowRules(true);
            if (page == "help")
            {
                HelpPage.SetReturnToFeature(topicId is null ? null : () => RequestNavigation(previous, previousSource));
                HelpPage.OnNavigatedTo(topicId);
            }
            if (binding is not null && source is not null && ReferenceEquals(_displayedDeviceSource, source))
                await DevicesPage.FocusMappingAsync(binding, () => IsCurrentRequest(revision));
        }
        catch (OperationCanceledException) when (!IsCurrentRequest(revision)) { }
        catch (Exception error) when (RuntimeErrors.IsExpected(error))
        {
            if (IsCurrentRequest(revision)) _viewModel.ReportApplicationError(error.Message);
        }
        finally
        {
            if (revision == _navigationRevision) _navigationPending = false;
            if (_deviceNavigationRefreshPending && !_navigationPending)
            {
                _deviceNavigationRefreshPending = false;
                _dispatcherQueue.TryEnqueue(RefreshDeviceNavigation);
            }
        }
    }

    // A scan that loses a device to the operation gate leaves that card at zero
    // capabilities and never retries it; one delayed rescan recovers it.
    private async Task RetryColdDiagnosticsAsync(int revision)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), _lifetime.Token);
            if (revision != _diagnosticsRevision || !_viewModel.Refresh.DiagnosticsRebuildEnabled || _viewModel.StartupScanPending) return;
            var cold = _viewModel.Diagnostics.Rows.Any(row =>
                row.ProtocolDetails.Count > 0 &&
                row.ProtocolDetails.All(detail => !detail.IsAvailable));
            if (cold) _viewModel.Refresh.RequestDeviceRefresh("diagnostics-cold");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
    }

    // Select a child after the native toggle, without reopening a group the user just collapsed.
    private void NavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (_suppressDeviceNavigationInvoke) return;
        if (_syncingDeviceNavigation) return;
        if (ReferenceEquals(args.InvokedItemContainer, HelpNavigationItem) &&
            IsPageCurrent("help"))
        {
            HelpPage.ShowHome();
            return;
        }

        // A child click can bubble a second ItemInvoked for the group. Never let
        // that fallback replace the child the user actually selected.
        if (!ReferenceEquals(args.InvokedItemContainer, DevicesNavigationItem) ||
            DevicesNavigationItem.SelectsOnInvoked) return;
        var revision = _navigationRevision;
        _dispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentRequest(revision)) return;
            if (!DevicesNavigationItem.IsExpanded) return;
            if (RootNavigationView.SelectedItem is NavigationViewItem selected &&
                DevicesNavigationItem.MenuItems.Contains(selected)) return;
            if (DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().FirstOrDefault() is { } first)
                RootNavigationView.SelectedItem = first;
        });
    }

    private void ApplyDarkTheme()
    {
        RootLayout.RequestedTheme = AppThemeService.IsLightTheme
            ? ElementTheme.Light
            : ElementTheme.Dark;
        RootNavigationView.RequestedTheme = AppThemeService.IsLightTheme
            ? ElementTheme.Light
            : ElementTheme.Dark;
        ApplyTitleBarColors();
    }

    private void ApplyTitleBarColors()
    {
        var titleBar = AppWindow.TitleBar;
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        // The title bar keeps one colour for the whole window lifetime. Switching it
        // when the launch overlay collapses reads as a flash at the end of the animation.
        var background = AppThemeService.GetCanvasColor();
        var foreground = AppThemeService.GetDataColor();
        var hoverBackground = AppThemeService.GetHoverColor();
        var pressedBackground = AppThemeService.GetPressedColor();

        AppTitleBar.Background = (Brush)Application.Current.Resources["CanvasBrush"];
        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = foreground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hoverBackground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressedBackground;
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    private void ResizeForCurrentDisplay()
    {
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workArea = displayArea.WorkArea;
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1d;
        var maxWidth = Math.Max(800, workArea.Width - 48);
        var maxHeight = Math.Max(600, workArea.Height - 48);
        // Saved geometry is physical pixels. Restoring a size captured on a 100% display
        // would be too narrow on a 200% one, so it is clamped to the same logical minimum
        // the resize handler enforces.
        var minimumWidth = Math.Min((int)Math.Round(MinimumWindowWidth * scale), maxWidth);
        var minimumHeight = Math.Min((int)Math.Round(MinimumWindowHeight * scale), maxHeight);
        var defaultWidth = Math.Min((int)Math.Round(1180 * scale), maxWidth);
        var defaultHeight = Math.Min((int)Math.Round(800 * scale), maxHeight);
        var width = Math.Clamp(
            _behaviorSettings.WindowWidth > 0
                ? Math.Max(_behaviorSettings.WindowWidth, defaultWidth)
                : defaultWidth,
            minimumWidth,
            maxWidth);
        var height = Math.Clamp(
            _behaviorSettings.WindowHeight > 0
                ? Math.Max(_behaviorSettings.WindowHeight, defaultHeight)
                : defaultHeight,
            minimumHeight,
            maxHeight);
#if DEBUG
        width = QaWindowDimension("OPENSSYNAPSE_QA_WINDOW_WIDTH", width, scale, minimumWidth, maxWidth);
        height = QaWindowDimension("OPENSSYNAPSE_QA_WINDOW_HEIGHT", height, scale, minimumHeight, maxHeight);
        if (App.StartupQaMode == "visible")
        {
            AppWindow.MoveAndResize(new(-20000, -20000, width, height));
            return;
        }
#endif
        var bounds = new RectInt32(
            workArea.X + Math.Max(0, (workArea.Width - width) / 2),
            workArea.Y + Math.Max(0, (workArea.Height - height) / 2),
            width,
            height);
        AppWindow.MoveAndResize(bounds);
    }

#if DEBUG
    private static int QaWindowDimension(
        string variable,
        int fallback,
        double scale,
        int minimum,
        int maximum) =>
        int.TryParse(Environment.GetEnvironmentVariable(variable), out var logical) && logical > 0
            ? Math.Clamp((int)Math.Round(logical * scale), minimum, maximum)
            : fallback;
#endif
}
