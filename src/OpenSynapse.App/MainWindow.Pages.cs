using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using System.Runtime.InteropServices;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Core.Storage;
using OpenSynapse.App.Runtime;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private FrameworkElement? _overviewPage;
    private DevicesPage? _devicesPage;
    internal Dictionary<string, string> DeviceSectionPreferences { get; } = new(StringComparer.Ordinal);
    private LightingStudioPage? _lightingStudioPage;
    private ProfilesPage? _profilesPage;
    private MacrosPage? _macrosPage;
    private SettingsPage? _settingsPage;
    private DiagnosticsPage? _diagnosticsPage;
    private HelpPage? _helpPage;
    private readonly HelpViewModel _helpViewModel = new();
    private string _currentPage = "overview";
    private readonly List<string> _pageUseOrder = [];

    private int PageCacheLimit => LiteModePolicy.PageCacheLimit(_viewModel.IsLiteMode, _devicesPage is not null);

    private bool OverviewLoadFailed => _overviewPage is not null and not OverviewPage;
    private FrameworkElement OverviewContent => EnsureCachedPage("overview", ref _overviewPage, CreateOverviewPage);
    private DevicesPage DevicesPage => EnsureCachedPage("devices", ref _devicesPage, CreateDevicesPage);
    private LightingStudioPage LightingStudioPage =>
        EnsureCachedPage("studio", ref _lightingStudioPage, CreateLightingStudioPage);
    private ProfilesPage ProfilesPage => EnsureCachedPage("profiles", ref _profilesPage, CreateProfilesPage);
    private MacrosPage MacrosPage => EnsureCachedPage("macros", ref _macrosPage, CreateMacrosPage);
    private SettingsPage SettingsPage => EnsureCachedPage("settings", ref _settingsPage, CreateSettingsPage);
    private DiagnosticsPage DiagnosticsPage =>
        EnsureCachedPage("diagnostics", ref _diagnosticsPage, CreateDiagnosticsPage);
    private HelpPage HelpPage => EnsureCachedPage("help", ref _helpPage, CreateHelpPage);

    private T EnsureCachedPage<T>(string key, ref T? page, Func<T> create)
        where T : FrameworkElement
    {
        if (page is { } existing)
        {
            return existing;
        }

        // The page must survive its own trim, or the ref above is cleared and
        // this returns null while the caller still holds the instance.
        var created = create();
        page = created;
        TouchPage(key);
        TrimPageCache(key);
        return created;
    }

    private FrameworkElement CreateOverviewPage()
    {
        OverviewPage page;
        try
        {
            page = new OverviewPage();
        }
        catch (Exception error) when (error is COMException or InvalidCastException or XamlParseException or OutOfMemoryException)
        {
            // Never attach a partially connected XAML tree or retry it on every navigation event.
            _diagnosticLog.TryWrite("launch", error is OutOfMemoryException
                ? "Overview construction failed: out of memory."
                : $"Overview construction failed (0x{error.HResult:X8}): {error}");
            var message = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
            Localized.SetUid(message, "Text_4B4189B0");
            var retry = new Button { HorizontalAlignment = HorizontalAlignment.Center };
            Localized.SetUid(retry, "SettingAutoApplyRetry");
            retry.Click += (_, _) =>
            {
                if (!IsPageCurrent("overview") || !OverviewLoadFailed) return;
                ReleasePage("overview");
                ShowPage("overview");
            };
            return AddPage(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 12,
                Children = { message, retry },
            });
        }
        page.DataContext = _viewModel;
        page.DeviceRequested += OnOverviewDeviceRequested;
        page.VisibilityChanged += UpdatePerformanceSamplingState;
        return AddPage(page);
    }

    private void InitializeHome()
    {
        _viewModel.Home.QuickActionRequested += OnHomeQuickActionAsync;
        _viewModel.DeviceRules.EnabledChanged += enabled => _viewModel.SetApplicationSwitchingEnabled(enabled);
        _viewModel.SuspendStudioLightingForDisplay = SuspendStudioLightingForDisplayAsync;
        _viewModel.ResumeStudioLightingForDisplay = ResumeStudioLightingAfterExternalAsync;
        _viewModel.InvalidateStudioLightingState = InvalidateStudioLightingStateAsync;
        _viewModel.RazerHid.DeviceIoPauseAsyncHandler = OnRazerDeviceIoPauseChangedAsync;
        _viewModel.Refresh.SetStudioLightingTarget = SetStudioLightingTargetAsync;
        _viewModel.Refresh.RearmStudioLighting = RearmStudioLightingAfterWakeAsync;
        _viewModel.Profiles.CaptureStudioLightingAsync = CaptureProfileStudioLightingAsync;
        _viewModel.SuspendStudioForChroma = () =>
            _lightingStudioPage?.ViewModel?.SuspendForExternalAsync() ?? Task.CompletedTask;
        _viewModel.ResumeStudioAfterChroma = ResumeStudioLightingAfterExternalAsync;
        _viewModel.CancelStudioResumeAfterChroma = () =>
            _lightingStudioPage?.ViewModel?.DiscardSuspendedOutput();
    }

    private Task OnHomeQuickActionAsync(string id, string? argument, CancellationToken cancellationToken)
    {
        if (id == HomeLayoutSettings.OpenStudio) RequestNavigation("studio");
        return Task.CompletedTask;
    }

    private DevicesPage CreateDevicesPage()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // An inherited DataContext goes null when the page cache detaches this page,
        // so a refresh that resumes after eviction would crash on ViewModel.
        var page = new DevicesPage(this) { DataContext = _viewModel };
        var constructed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        page.SetLiteMode(_viewModel.IsLiteMode);
        page.RefreshLightingPresetOptions();
        AddPage(page);
        var attached = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _diagnosticLog.TryWrite("navigation", $"Devices page created: constructor={constructed:0}ms attach={attached - constructed:0}ms total={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0}ms.");
        return page;
    }

    private LightingStudioPage CreateLightingStudioPage()
    {
        var page = new LightingStudioPage { Host = this };
        _viewModel.SuspendStudioLighting = SuspendStudioLightingAsync;
        _viewModel.StudioLightingActive = () => _lightingStudioPage?.ViewModel?.IsApplied == true;
        var sampler = new StudioInputSampler();
        _studioInputSampler = sampler;
        page.Initialize(
            _bladeLightingController,
            () => _viewModel.CurrentDeviceDescriptors,
            BuildStudioDevices,
            CreateStudioHidRouter(sampler),
            sampler,
            CreateStudioArgbRouter(sampler),
            CreateStudioHeadsetRouter(sampler),
            CreateStudioChromaRouter(sampler),
            _viewModel.RestoreStudioLightingAsync,
            CreateStudioIotRouter(sampler),
            CreateStudioAsRockRouter(sampler),
            ReadStudioOnboardProfileAsync,
            CreateStudioCoolingPadRouter(sampler));
        if (page.ViewModel is { } studio)
        {
            studio.SetOnboardProfileNameReader(ReadStudioOnboardProfileNamesAsync);
            studio.SetOnboardProfileWriter(WriteStudioOnboardProfileAsync);
            studio.StudioLog = message => _diagnosticLog.TryWrite("lighting-studio", message);
            studio.BeforeApply = () => _viewModel.CancelRuleLightingTakeoverAsync();
            studio.IsRuleLightingActive = () => _viewModel.RuleLightingActive;
            studio.IsExternalLightingActive = () => !_viewModel.Refresh.IsDisplayAvailable ||
                _viewModel.Refresh.IsDeviceIoPaused ||
                (!_viewModel.RuleLightingActive && _viewModel.ChromaLightingActive?.Invoke() == true);
        }
        _studioDevicesDirty = true;
        return AddPage(page);
    }

    private void AddHeadsetStudioDevice(List<StudioDeviceOption> options)
    {
        if (_viewModel.Accessories.SelectedHeadsetAudioConnection is not { } headset)
        {
            return;
        }

        if (headset.Transport == RazerHeadsetAudioTransport.Jolie64)
        {
            options.Add(new StudioDeviceOption(
                headset.Name,
                null,
                headset.DevicePath,
                headset.ProductId,
                1,
                RazerMakoXChromaService.LedCount,
                Category: "headset") { IsOutputAvailable = headset.HasControlInterface });
            return;
        }

        if (headset.Transport == RazerHeadsetAudioTransport.KrakenBase37 &&
            _viewModel.RazerHid.FindKrakenConnection(headset) is { IsReady: true })
        {
            options.Add(new StudioDeviceOption(
                headset.Name,
                null,
                headset.DevicePath,
                headset.ProductId,
                1,
                1,
                Category: "headset"));
        }
    }

    private StudioHeadsetOutputRouter? CreateStudioHeadsetRouter(StudioInputSampler sampler) =>
        new(
            () => _viewModel.Accessories.SelectedHeadsetAudioConnection,
            (rows, columns) => sampler.Sample(rows, columns),
            krakenLighting: _viewModel.RazerHid.SpecialLightingService,
            krakenConnection: _viewModel.RazerHid.FindKrakenConnection,
            beforeConnectionTakeOver: _viewModel.Accessories.StopHeadsetSoftwareEffectAsync);

    private ProfilesPage CreateProfilesPage()
    {
        var page = new ProfilesPage { Host = this, DataContext = _viewModel };
        return AddPage(page);
    }

    private MacrosPage CreateMacrosPage()
    {
        var page = new MacrosPage { Host = this };
        page.OpenEditorRequested += (_, _) => OpenMacroEditorWindow();
        return AddPage(page);
    }

    private SettingsPage CreateSettingsPage()
    {
        var page = new SettingsPage { Host = this, DataContext = _viewModel };
        page.SetLiteMode(_viewModel.IsLiteMode);
        page.Initialize();
        page.InitializeBehaviorSettingsUi();
        page.InitializeUpdateUi();
        page.UpdateChromaRestStatusTimer(IsMainWindowVisible);
        return AddPage(page);
    }

    private DiagnosticsPage CreateDiagnosticsPage()
    {
        // Same reason as the devices page: an evicted page must keep a view model,
        // or the refresh that resumes after the detach crashes on ViewModel.
        var page = new DiagnosticsPage { Host = this, DataContext = _viewModel };
        return AddPage(page);
    }

    private HelpPage CreateHelpPage()
    {
        _helpViewModel.RefreshLocalization();
        var page = new HelpPage { DataContext = _helpViewModel };
        page.PageNavigationRequested += RequestNavigation;
        return AddPage(page);
    }

    private T AddPage<T>(T page) where T : FrameworkElement
    {
        page.Visibility = Visibility.Collapsed;
        PageHost.Children.Add(page);
        MemoryTrace.PageHostCount = PageHost.Children.Count;
        Localized.RefreshTree(page);
        return page;
    }

    private FrameworkElement EnsurePage(string page)
    {
        FrameworkElement view = page switch
        {
            "devices" => DevicesPage,
            "studio" => LightingStudioPage,
            "profiles" => ProfilesPage,
            "macros" => MacrosPage,
            "settings" => SettingsPage,
            "diagnostics" => DiagnosticsPage,
            "help" => HelpPage,
            _ => OverviewContent,
        };
        TouchPage(page);
        return view;
    }

    private void ShowPage(string page)
    {
        _currentPage = page;
        var view = EnsurePage(page);
        var wasVisible = view.Visibility == Visibility.Visible;
        foreach (var child in PageHost.Children.OfType<FrameworkElement>())
        {
            if (!ReferenceEquals(child, view))
            {
                child.Visibility = Visibility.Collapsed;
            }
        }

        view.Visibility = Visibility.Visible;
        TrimPageCache();
        MemoryTrace.Snapshot($"page-{page}");
        if (view is OverviewPage overview)
        {
            overview.RefreshLayout();
            UpdatePerformanceSamplingState();
        }
        if (wasVisible)
        {
            return;
        }

        // A dependent opacity animation re-composites the whole page on the UI
        // thread; switching pages is faster without it.
        view.Opacity = 1;
    }

    private void InitializePageHost() => ShowPage(_viewModel.IsLiteMode ? "devices" : "overview");

    private bool IsPageCurrent(string page) =>
        StringComparer.Ordinal.Equals(_currentPage, page);

    private void TouchPage(string page)
    {
        _pageUseOrder.Remove(page);
        _pageUseOrder.Add(page);
        MemoryTrace.PageCacheCount = _pageUseOrder.Count;
        MemoryTrace.PageCacheKeys = string.Join(',', _pageUseOrder);
    }

    private void TrimPageCache(string? keep = null)
    {
        while (_pageUseOrder.Count > PageCacheLimit)
        {
            var oldest = _pageUseOrder.FirstOrDefault(page =>
                !StringComparer.Ordinal.Equals(page, _currentPage) &&
                !StringComparer.Ordinal.Equals(page, keep) &&
                !IsPinned(page));
            if (oldest is null)
            {
                break;
            }

            ReleasePage(oldest);
        }
    }

    /// <summary>
    /// Devices own an idle grace period and protect local editors. Their cache
    /// releases the page directly once it can safely discard the current controls.
    /// Releasing the studio page stops its output pump and restores every device's
    /// baseline, so evicting it while an effect is applied silently ends that effect.
    /// </summary>
    private bool IsPinned(string page) =>
        StringComparer.Ordinal.Equals(page, "devices") ||
        (page == "settings" && (_settingsPage?.InstallingComponents == true || _settingsPage?.IsUpdating == true)) ||
        (StringComparer.Ordinal.Equals(page, "studio") &&
         _lightingStudioPage?.ViewModel is { } studio && (studio.IsApplied || studio.HasSuspendedOutput));

    internal void ReleaseInactiveDevicesPage(DevicesPage page)
    {
        if (!ReferenceEquals(_devicesPage, page) || IsPageCurrent("devices") || _navigationPending ||
            _deviceSelection is not null || page.Visibility != Visibility.Collapsed) return;
        ReleasePage("devices");
    }

    private void ReleasePage(string page)
    {
        FrameworkElement? view = page switch
        {
            "overview" => _overviewPage,
            "devices" => _devicesPage,
            "studio" => _lightingStudioPage,
            "profiles" => _profilesPage,
            "macros" => _macrosPage,
            "settings" => _settingsPage,
            "diagnostics" => _diagnosticsPage,
            "help" => _helpPage,
            _ => null,
        };
        if (view is not null)
        {
            if (view is DiagnosticsPage diagnostics)
            {
                // Clear the repeater's source while its native peer is still alive;
                // a removed ItemsRepeater keeps the subscription and fails later.
                diagnostics.Shutdown();
            }
            PageHost.Children.Remove(view);
            MemoryTrace.PageHostCount = PageHost.Children.Count;
            switch (view)
            {
                case OverviewPage overview:
                    overview.DataContext = null;
                    break;
                case DevicesPage devices:
                    if (_selectedDeviceKey is { } deviceKey)
                        _deviceScrollOffsets[deviceKey] = devices.ScrollOffset;
                    _displayedDeviceSource = null;
                    devices.Shutdown();
                    break;
                case LightingStudioPage studio:
                    studio.Shutdown();
                    _studioInputSampler = null;
                    break;
                case SettingsPage settings:
                    settings.Shutdown();
                    break;
            }
        }

        switch (page)
        {
            case "overview":
                _overviewPage = null;
                break;
            case "devices":
                _devicesPage = null;
                break;
            case "studio":
                _lightingStudioPage = null;
                break;
            case "profiles":
                _profilesPage = null;
                break;
            case "macros":
                _macrosPage = null;
                break;
            case "settings":
                _settingsPage = null;
                break;
            case "diagnostics":
                _diagnosticsPage = null;
                break;
            case "help":
                _helpPage = null;
                break;
        }
        _pageUseOrder.Remove(page);
        MemoryTrace.PageCacheCount = _pageUseOrder.Count;
        MemoryTrace.PageCacheKeys = string.Join(',', _pageUseOrder);
    }
}
