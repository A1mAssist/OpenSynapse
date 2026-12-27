using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Collections.Specialized;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace OpenSynapse.App;

public sealed partial class MainWindow : Window
{
    // Logical pixels: 640 px page content + 48 px compact navigation pane.
    private const int MinimumWindowWidth = 700;
    private const int MinimumWindowHeight = 480;
    private const int ShowWindowRestore = 9;
    private const int MinimumLaunchDurationMilliseconds = 650;
    private readonly MainViewModel _viewModel;
    private readonly AppBehaviorSettings _behaviorSettings;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly LocalDiagnosticLog _diagnosticLog = new();
    private volatile bool _batteryPrimingEnabled = true;
    private readonly bool _silentLaunch;
    private readonly Func<bool, Task>? _setBladeIndicatorDisplayAvailable;
    private readonly Func<bool, Task>? _setChromaRestEnabled;
    private readonly Func<ChromaRestSnapshot>? _getChromaRestSnapshot;
    private readonly Func<string, bool, Task>? _setChromaSourceAllowed;
    private readonly Action<bool>? _setTaskbarStatusEnabled;
    private readonly Action<bool>? _refreshTaskbarStatus;
    private readonly IBladeLightingController? _bladeLightingController;
    private StudioInputSampler? _studioInputSampler;
    private DisplayPowerNotification? _displayPowerNotification;
    private bool _trayLifecycleEnabled;
    private bool _performanceOverlayEnabled;
    private bool _exitRequested;
    private bool _exitPreparing;
    private bool _enforcingMinimumSize;
    private int _workingSetTrimVersion;

    internal MainViewModel ViewModel => _viewModel;
    internal CancellationToken LifetimeToken => _lifetime.Token;
    internal AppBehaviorSettings BehaviorSettings => _behaviorSettings;
    internal Func<bool, Task>? SetChromaRestEnabled => _setChromaRestEnabled;
    internal Func<ChromaRestSnapshot>? GetChromaRestSnapshot => _getChromaRestSnapshot;
    internal Func<string, bool, Task>? SetChromaSourceAllowed => _setChromaSourceAllowed;
    internal void SetTaskbarStatusEnabled(bool enabled)
    {
        _setTaskbarStatusEnabled?.Invoke(enabled);
        UpdatePerformanceSamplingState();
    }
    internal void RefreshTaskbarStatus(bool readBatteries = true) => _refreshTaskbarStatus?.Invoke(readBatteries);
    internal Grid RootLayoutElement => RootLayout;

    internal MainWindow(
        MainViewModel viewModel,
        AppBehaviorSettings behaviorSettings,
        bool silentLaunch = false,
        Func<bool, Task>? setChromaRestEnabled = null,
        Func<ChromaRestSnapshot>? getChromaRestSnapshot = null,
        Func<bool, Task>? setBladeIndicatorDisplayAvailable = null,
        Func<string, bool, Task>? setChromaSourceAllowed = null,
        IBladeLightingController? bladeLightingController = null,
        Action<bool>? setTaskbarStatusEnabled = null,
        Action<string>? displayPowerDiagnostic = null,
        Action<bool>? refreshTaskbarStatus = null)
    {
        _viewModel = viewModel;
        _bladeLightingController = bladeLightingController;
        _behaviorSettings = behaviorSettings;
        _setChromaRestEnabled = setChromaRestEnabled;
        _getChromaRestSnapshot = getChromaRestSnapshot;
        _setChromaSourceAllowed = setChromaSourceAllowed;
        _setTaskbarStatusEnabled = setTaskbarStatusEnabled;
        _refreshTaskbarStatus = refreshTaskbarStatus;
        _setBladeIndicatorDisplayAvailable = setBladeIndicatorDisplayAvailable;
        _silentLaunch = silentLaunch;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException(AppStrings.Text("Text_693F327E"));
        _viewModel.Refresh.SetDeviceWatchActive(false);
        InitializeComponent();
        InitializeNavigationPaneResize();
        InitializeDeviceNavigationPointerDrag();
        // Lite hides CPU advanced controls; skip startup reads that touch PawnIO/the service.
        if (!_viewModel.IsLiteMode) { _ = _viewModel.CpuPower.RefreshCpuPowerLimitSafelyAsync(); _ = _viewModel.CpuCurve.RefreshSafelyAsync(); }
        RootNavigationView.DataContext = _viewModel;
        ApplyLiteMode();
        _viewModel.Hue.Configure(_behaviorSettings.HueBridgeHost, _behaviorSettings.HueAppKey);
        _viewModel.Hue.Persist = (host, appKey) =>
        {
            _behaviorSettings.HueBridgeHost = host;
            _behaviorSettings.HueAppKey = appKey;
            _behaviorSettings.Save();
        };
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _viewModel.Macros.SetMacroDispatcher(_dispatcherQueue);
        _viewModel.Macros.SetMacroOwnWindowForegroundPredicate(() => IsOwnForegroundWindow(windowHandle));
        _viewModel.Blade.SetPadlessHyperBoostConfirmation(
            () => DevicesPage.ConfirmPadlessHyperBoostAsync());
        _viewModel.Blade.SetPadlessHyperBoostAccepted(_behaviorSettings.PadlessHyperBoostAccepted);
        InitializePageHost();
        InitializeHome();
        RefreshDeviceNavigation();
        Localized.RefreshTree(RootLayout);
        RootLayout.Loaded += (_, _) =>
        {
            Localized.RefreshTree(RootLayout);
#if DEBUG
            StartPageIfRequested();
#endif
            // The first activation can run before XAML has a XamlRoot. Reapply the saved
            // geometry once the layout is live so a low-DPI fallback cannot pin the window
            // to the minimum size for the rest of the session.
            ResizeForCurrentDisplay();
        };
        var appIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenSynapse.ico");
        if (File.Exists(appIconPath))
        {
            AppWindow.SetIcon(appIconPath);
        }
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Profiles.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RazerHid.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RazerHid.Devices.CollectionChanged += OnRazerHidDevicesChanged;
        _viewModel.RazerHid.Devices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.BleDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.AwBleHeadsetDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.ApBleHeadsetDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.BlackSharkDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.HeadsetAudioDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.KeyboardDevices.CollectionChanged += OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.ChromaDevices.CollectionChanged += OnRazerHidDevicesChanged;
        _viewModel.Accessories.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Display.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Blade.PropertyChanged += OnViewModelPropertyChanged;
        WindowAppearance.Apply(this);
        ApplyDarkTheme();
        Activated += OnActivated;
        Closed += OnClosed;
        AppThemeService.ThemeChanged += OnAppThemeChanged;
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.Changed += OnAppWindowChanged;
        _displayPowerNotification = new DisplayPowerNotification(
            this,
            _viewModel,
            _dispatcherQueue,
            _setBladeIndicatorDisplayAvailable,
            _lifetime.Token,
            displayPowerDiagnostic,
            () => _behaviorSettings.TurnOffPeripheralLightingOnShutdown,
            () => _behaviorSettings.TurnOffPeripheralLightingOnDisplayOff);
        _displayPowerNotification.Initialize();
        InitializeBladePowerModes();
        InitializeGpuRecovery();
        _settingsPage?.UpdateChromaRestStatusTimer(IsMainWindowVisible);
    }

    internal void RefreshLocalizationAfterLanguageChange()
    {
        Localized.Refresh();
        Localized.RefreshTree(RootLayout);
        _lightingStudioPage?.RefreshLocalization();
        _devicesPage?.RefreshLightingPresetOptions();
        _devicesPage?.RefreshPowerModeLocalization();
        if (!_viewModel.IsLiteMode)
        {
            _devicesPage?.RefreshDedicatedGpuMode();
        }
        _settingsPage?.RefreshAboutLocalization();
        _macroEditorWindow?.RefreshLocalization();
        _presetEditorWindow?.RefreshLocalization();
        ((App)Application.Current).RefreshTrayLocalization();
        RefreshIntroductionLocalization();
        _performanceOverlayWindow?.RefreshLocalization();
        _helpViewModel.RefreshLocalization();
    }

    internal void RefreshLightingPresetOptions() => _devicesPage?.RefreshLightingPresetOptions();

    /// <summary>
    /// Repaints the native title bars and tray menu, and propagates the active
    /// theme to already-open secondary windows. XAML re-reads the shared brush
    /// instances on the next frame.
    /// </summary>
    internal void RefreshTheme()
    {
        ApplyDarkTheme();
        WindowAppearance.Refresh(this);
        ((App)Application.Current).RefreshTrayLocalization();
        _bladeFanCurveWindow?.RefreshTheme();
        _macroEditorWindow?.RefreshTheme();
        _presetEditorWindow?.RefreshTheme();
    }

    private void OnAppThemeChanged()
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            RefreshTheme();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(RefreshTheme);
        }
    }

    internal void RefreshAdvancedFeaturesVisibility() => _devicesPage?.RefreshAdvancedFeaturesVisibility();

    internal void InitializePicker(object picker) =>
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(this));

    internal void RequestActivation() => _dispatcherQueue.TryEnqueue(RestoreAndActivate);

    internal void EnableTrayLifecycle() => _trayLifecycleEnabled = true;

    internal void DisableTrayLifecycle() => _dispatcherQueue.TryEnqueue(() =>
    {
        _trayLifecycleEnabled = false;
        RestoreAndActivate();
    });

    internal void RequestExit() => _dispatcherQueue.TryEnqueue(async () =>
    {
        if (_exitRequested || _exitPreparing)
        {
            return;
        }

        _exitPreparing = true;
        try
        {
            if (_macroEditorWindow is { } editor && !await editor.PrepareCloseAsync()) return;
            _exitRequested = true;
            _introductionPendingAfterLaunch = false;
            IntroductionOverlay.Visibility = Visibility.Collapsed;
            SetIntroductionTarget(null);
            await CloseIntroductionTipAsync();
            _introductionStep = -1;
            Close();
        }
        finally { _exitPreparing = false; }
    });

    private void RestoreAndActivate()
    {
        AppWindow.IsShownInSwitchers = true;
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ShowWindow(windowHandle, ShowWindowRestore);
        Activate();
        SetForegroundWindow(windowHandle);
        UpdatePerformanceSamplingState();
        _viewModel.ResetBatteryPrimeBackoff();
        // Paint from the last snapshot first; a full discovery pass is deferred
        // until the window is visible and only when the device cards are current.
        _viewModel.Refresh.RehydrateCachedDevices();
        _viewModel.Refresh.RequestDeviceReadout();
        // Opening the window is the user's cue that the strip should show the
        // same fresh reading as the tray, not wait for the next battery tick.
        _refreshTaskbarStatus?.Invoke(true);
        TryPromptForStartupUpdate();
    }

    private async Task RefreshRestoredWindowAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), _lifetime.Token);
            if (!IsMainWindowVisible) return;
            // The devices page owns the optional accessory cards; other pages stay
            // on the cached rows until their own navigation requests a refresh.
            if (_currentPage == "devices")
            {
                _viewModel.Refresh.RequestDeviceRefresh("window-restored");
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint windowHandle, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint windowHandle);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(nint process);

    /// <summary>
    /// A tray app's resident pages are pure cost while hidden. Windows pages them
    /// back in on the next activation, so a short grace period avoids churn from
    /// quick open/close.
    /// </summary>
    private async Task TrimWorkingSetAfterHideAsync()
    {
        var version = ++_workingSetTrimVersion;
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (version != _workingSetTrimVersion || _exitRequested || AppWindow.IsVisible) return;
        using var process = Process.GetCurrentProcess();
        _ = EmptyWorkingSet(process.Handle);
    }

    private void SaveWindowSize()
    {
        var size = AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0 ||
            (size.Width == _behaviorSettings.WindowWidth && size.Height == _behaviorSettings.WindowHeight))
        {
            return;
        }

        _behaviorSettings.WindowWidth = size.Width;
        _behaviorSettings.WindowHeight = size.Height;
        try
        {
            _behaviorSettings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            // Closing the app must not fail because the optional geometry file is unavailable.
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveWindowSize();
        if (_exitPreparing && !_exitRequested)
        {
            args.Cancel = true;
            return;
        }
        if (!_trayLifecycleEnabled && !_exitRequested && _macroEditorWindow is not null)
        {
            args.Cancel = true;
            RequestExit();
            return;
        }
        if (!_trayLifecycleEnabled || _exitRequested)
        {
            _batteryPrimingEnabled = false;
            return;
        }

        args.Cancel = true;
        sender.Hide();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        var visible = IsMainWindowVisible;
        if (args.DidVisibilityChange || visible != _viewModel.MainWindowVisible)
        {
            UpdatePerformanceSamplingState();
            if (visible)
            {
                _workingSetTrimVersion++;
            }
            else
            {
                _ = TrimWorkingSetAfterHideAsync();
            }
            _settingsPage?.UpdateChromaRestStatusTimer(visible);
            if (visible) RequestStudioDeviceRefresh();
            if (args.DidVisibilityChange && visible)
            {
                // Re-opening the window is the user's cue that the saved lighting should be live.
                _viewModel.Lighting.ShadowFingerprint = string.Empty;
                _viewModel.ResetBatteryPrimeBackoff();
                _viewModel.Refresh.RehydrateCachedDevices();
                _ = RefreshRestoredWindowAsync();
            }
        }

        if (!visible || !args.DidSizeChange || _enforcingMinimumSize)
        {
            return;
        }

        var workArea = DisplayArea.GetFromWindowId(sender.Id, DisplayAreaFallback.Primary).WorkArea;
        // AppWindow.Size is physical pixels; the page floor is logical.
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1d;
        var minimumWidth = Math.Min((int)Math.Round(MinimumWindowWidth * scale), workArea.Width);
        var minimumHeight = Math.Min((int)Math.Round(MinimumWindowHeight * scale), workArea.Height);
        var size = sender.Size;
        var width = Math.Max(size.Width, minimumWidth);
        var height = Math.Max(size.Height, minimumHeight);
        if (width == size.Width && height == size.Height)
        {
            return;
        }

        _enforcingMinimumSize = true;
        try
        {
            sender.Resize(new SizeInt32(width, height));
        }
        finally
        {
            _enforcingMinimumSize = false;
        }
    }

    /// <summary>
    /// Startup-registration path: the window is created but never activated, so the
    /// compositor paints no frame. The runtime still starts and the tray takes over;
    /// the first tray click activates the window normally.
    /// </summary>
    internal void StartHiddenLaunch()
    {
        Activated -= OnActivated;
        LaunchProgressRing.IsActive = false;
        FinishLaunchOverlay();
        ResizeForCurrentDisplay();
        _ = InitializeRuntimeAsync();
    }

    private async void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= OnActivated;
        if (_silentLaunch)
        {
            _viewModel.MainWindowVisible = false;
            AppWindow.Hide();
            LaunchProgressRing.IsActive = false;
            FinishLaunchOverlay();
        }
        UpdatePerformanceSamplingState();
        ResizeForCurrentDisplay();
        var launchStarted = Stopwatch.GetTimestamp();
        LaunchStatusText.Text = AppStrings.Text("Text_528DF7D8");
        SetLaunchProgress(1, 10);
        var initializationTask = InitializeRuntimeAsync();

        var remaining = TimeSpan.FromMilliseconds(MinimumLaunchDurationMilliseconds) -
            Stopwatch.GetElapsedTime(launchStarted);
        var minimumDurationTask = remaining > TimeSpan.Zero
            ? Task.Delay(remaining, _lifetime.Token)
            : Task.CompletedTask;
        try
        {
            await Task.WhenAll(initializationTask, minimumDurationTask);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }

        if (_silentLaunch)
        {
            return;
        }
        SetLaunchProgress(3, 100);
        if (HasSeenIntroduction || OverviewLoadFailed)
        {
            LaunchStatusText.Text = AppStrings.Text("Text_470691B2");
            HideLaunchOverlay();
        }
        else
        {
            _introductionPendingAfterLaunch = true;
            HideLaunchOverlay();
        }

        _ = initializationTask;
    }

    private async Task InitializeRuntimeAsync()
    {
        // Yield before hardware work so activation returns to the UI dispatcher.
        await Task.Yield();
        try
        {
            _diagnosticLog.TryWrite("launch", "Initializing profiles and device discovery.");
            // Start the cheap system sampler before profile and device work so CPU,
            // memory and storage have a first frame while the launch overlay is up.
            UpdatePerformanceSamplingState();
            if (LiteModePolicy.ShouldStartPerformanceSampling(_viewModel.IsLiteMode))
            {
                _ = ObserveBackgroundLoopAsync(
                    () => _viewModel.Telemetry.RunPerformanceLoopAsync(_lifetime.Token),
                    AppStrings.Text("Text_79DA5816"));
            }
            await _viewModel.InitializeProfileAsync(_lifetime.Token);
            SetLaunchProgress(2, 45);
            LaunchStatusText.Text = AppStrings.Text("LaunchScanningDevices");
            var scanned = await RefreshDevicesBeforeLaunchAsync();
            SetLaunchProgress(3, scanned ? 85 : 70);
            if (!scanned)
            {
                WindowsHidDiscovery.InvalidateInterfaceCache();
                _viewModel.RazerHid.InvalidateUnresolvedEndpointCache();
                _viewModel.RazerHid.InvalidateKeyboardMappingReplay();
                _viewModel.Refresh.RequestDeviceRefresh("startup-incomplete");
            }
            // The devices page may stay unloaded for the whole tray session; prime the
            // battery fields here so cards already have values when the window opens.
            PrimeDeviceBatteries();
            UpdatePerformanceSamplingState();
            _ = ObserveBackgroundLoopAsync(
                () => _viewModel.Refresh.RunDeviceWatchLoopAsync(_lifetime.Token),
                AppStrings.Text("Text_C2463C0F"));
            _ = ObserveBackgroundLoopAsync(
                () => _viewModel.Refresh.RunBladeTouchpadWatchLoopAsync(_lifetime.Token),
                AppStrings.Text("Text_19D052FF"));
            _viewModel.FullscreenPolling.Start(_lifetime.Token);
            LaunchStatusText.Text = AppStrings.Text("Text_470691B2");
            SetLaunchProgress(3, 95);
            _diagnosticLog.TryWrite("launch", "Device scan finished; checking for updates and restoring lighting.");
            if (!OverviewLoadFailed)
            {
                try { SettingsPage.StartStartupUpdateCheck(); }
                catch (Exception error) when (error is COMException or InvalidCastException or Microsoft.UI.Xaml.Markup.XamlParseException)
                {
                    _startupPromptPending = false;
                    _diagnosticLog.TryWrite("launch", $"Startup update UI unavailable: {error}");
                }
            }
            _ = RestoreAppliedStudioLightingAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _viewModel.ReportApplicationError(AppStrings.FormatText("ApplicationInitializationError",
                exception.Message));
        }
    }

    private async Task ObserveBackgroundLoopAsync(Func<Task> loop, string label)
    {
        try
        {
            await loop();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _viewModel.ReportApplicationError($"{label}: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>Runs battery priming without letting an unexpected failure escape the UI loop.</summary>
    private async void PrimeDeviceBatteries()
    {
        try
        {
            await _viewModel.PrimeDeviceBatteriesAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "battery",
                $"Battery priming failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppThemeService.ThemeChanged -= OnAppThemeChanged;
        StopGpuRecovery();
        StopBladePowerModes();
        _batteryPrimingEnabled = false;
        SaveWindowSize();
        _devicesPage?.Shutdown();
        _settingsPage?.Shutdown();
        _lightingStudioPage?.Shutdown();
        CloseBladeFanCurveWindow();
        ClosePerformanceOverlayWindow();
        CloseMacroEditorWindow();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Profiles.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.RazerHid.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.RazerHid.Devices.CollectionChanged -= OnRazerHidDevicesChanged;
        _viewModel.RazerHid.Devices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.BleDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.AwBleHeadsetDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.ApBleHeadsetDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.BlackSharkDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.HeadsetAudioDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.KeyboardDevices.CollectionChanged -= OnDeviceBatterySourcesChanged;
        _viewModel.Accessories.ChromaDevices.CollectionChanged -= OnRazerHidDevicesChanged;
        _viewModel.Accessories.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Display.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Blade.PropertyChanged -= OnViewModelPropertyChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        AppWindow.Changed -= OnAppWindowChanged;
        _displayPowerNotification?.Dispose();
        _displayPowerNotification = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _studioInputSampler = null;
    }
}
