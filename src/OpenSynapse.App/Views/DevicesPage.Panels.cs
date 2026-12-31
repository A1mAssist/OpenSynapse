using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static readonly Dictionary<string, string> PanelNames = new()
    {
        ["hue"] = nameof(HuePanel),
        ["iot"] = nameof(IotPanel),
        ["kraken"] = nameof(RazerHidKrakenPanel),
        ["blackshark"] = nameof(BlackSharkPanel),
        ["headsetaudio"] = nameof(HeadsetAudioPanel),
        ["keyboard"] = nameof(KeyboardPanel),
        ["gamepad"] = nameof(GamepadPanel),
        ["coolingpad"] = nameof(CoolingPadPanel),
        ["kiyo"] = nameof(KiyoPanel),
        ["chroma"] = nameof(ChromaPanel),
        ["awbleheadset"] = nameof(AwBleHeadsetPanel),
        ["apbleheadset"] = nameof(ApBleHeadsetPanel),
        ["ble"] = nameof(BlePanel),
        ["pack-mouse"] = nameof(PackMouseGroup),
        ["razer-hid"] = nameof(RazerHidDevicePanel),
        ["blade"] = nameof(BladeDevicePanel),
    };

    private readonly Dictionary<string, FrameworkElement> _loadedPanels = new();
    private readonly DevicePanelCache _panelCache;
    private string _deviceRoute = string.Empty;
    private string _sectionContext = string.Empty;

    private FrameworkElement EnsureDevicePanel(string route)
    {
        if (_loadedPanels.TryGetValue(route, out var existing)) return existing;

        var panel = (FrameworkElement)FindName(PanelNames[route]);
        if (route is "razer-hid" or "keyboard" or "ble" or "gamepad" or "blade")
        {
            if (_preview)
                foreach (var (_, name) in PageSections.DeferredCards((StackPanel)panel)) LoadDeviceCard(name);
            else InitializeDeviceSections();
        }
        else
        {
            if (route == "coolingpad") CoolingPadGear.SelectionRequested += CoolingPadPresetSelected;
            InitializePresetLighting(route);
            if (!_preview) _panelCache.Track(panel, () => panel.Visibility == Visibility.Visible, () => _loadedPanels.Remove(route));
        }
        if (route == "headsetaudio" && Host is not null)
        {
            HeadsetAudioPanel.Attach(ViewModel.Accessories, Lifetime);
            HeadsetAudioPanel.Host = Host;
        }
        if (route == "kraken") UpdateRecentLightingColorVisibility();
        if (Host is not null) Localized.RefreshTree(panel);
        if (route == "blade")
        {
            LoadWhenVisible(BladeFilterDriverCard, nameof(BladeFilterDriverContent), vm => vm.Blade.FilterDriverVisibility == Visibility.Visible);
            if (Host is not null) ViewModel.Blade.PropertyChanged += BladeFanTelemetryChanged;
        }
        _loadedPanels.Add(route, panel);
        return panel;
    }

    private FrameworkElement LoadDeviceCard(string name)
    {
        var body = (FrameworkElement)FindName(name);
        Localized.RefreshTree(body);
        switch (name)
        {
            case nameof(DeviceGroupPerformance): InitializeBladePerformance(); break;
            case nameof(DeviceGroupKeys) when Host is not null:
                ProfileShortcuts.Host = Host;
                ProfileShortcuts.InitializeBehaviorSettingsUi();
                ViewModel.Blade.RefreshTouchpadState();
                SyncTouchpadToggle();
                break;
            case nameof(DeviceGroupLighting):
                AutomationProperties.SetLabeledBy(KeyboardPower, LightingPowerLabel);
                AutomationProperties.SetLabeledBy(LogoPower, LogoPowerLabel);
                AutomationProperties.SetLabeledBy(LogoModeCombo, LogoTitle);
                InitializePresetLighting("blade");
                BladeBrightnessSlider.AddHandler(PointerPressedEvent, new PointerEventHandler(BladeBrightnessPointerPressed), true);
                BladeBrightnessSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler(BladeBrightnessPointerReleased), true);
                BladeBrightnessSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(BladeBrightnessPointerCaptureLost), true);
                UpdateRecentLightingColorVisibility();
                SyncBladeComboSelections();
                break;
            case nameof(DeviceGroupPower): SyncBladeComboSelections(); break;
            case nameof(DeviceGroupOther) when DataContext is MainViewModel: ArrangeBladeAuxCards(); break;
            case nameof(BladeThxAudio) when Host is not null: _ = ViewModel.ThxAudio.EnsureLoadedAsync(); break;
            case nameof(ApplicationRulesPanel) when Host is not null:
                ApplicationRulesPanel.Host = Host;
                ApplicationRulesPanel.DataContext = ViewModel.DeviceRules;
                ApplicationRulesPanel.BindDeviceRules();
                break;
            case nameof(RazerHidLightingSettingsGroup):
                InitializePresetLighting("razer-hid");
                HidChromaFrameRate.Attach(_mouseApplyQueue, () => Host?.LifetimeToken ?? default);
                UpdateRecentLightingColorVisibility();
                break;
            case nameof(HidWristRestInputs): InitializePresetLighting("wrist-rest"); break;
            case nameof(GamepadLighting): InitializePresetLighting("gamepad"); break;
            case nameof(BleLightingInputs): InitializePresetLighting("ble"); break;
            default: InitializeCardAutoApply(name); break;
        }
        return body;
    }

    private void CapsLockDeviceChanged(FrameworkElement host, DataContextChangedEventArgs args) =>
        host.Visibility = DevicePanels.CapsLockLightPicker.Supports(args.NewValue) ? Visibility.Visible : Visibility.Collapsed;

    private void CalibrationChanged(FrameworkElement host, DataContextChangedEventArgs args) =>
        host.Visibility = args.NewValue is SurfaceCalibrationViewModel ? Visibility.Visible : Visibility.Collapsed;

    // PageSections moves only the lightweight hosts. Realize each bound tree in its final parent once.
    private void LoadBladeContent(string name) => Localized.RefreshTree((FrameworkElement)FindName(name));

    private void LoadWhenVisible(FrameworkElement host, string name, Func<MainViewModel, bool> available)
    {
        if (_preview) LoadBladeContent(name);
        else DevicePanelCache.LoadWhenAvailable(host, available, () => LoadBladeContent(name));
    }

    private void InitializeBladePerformance()
    {
        LoadWhenVisible(BladeFixedRpmPanel, nameof(BladeFixedRpmControls), vm => vm.Fan.BladeFanFixedRpmVisibility == Visibility.Visible);
        LoadWhenVisible(BladeCustomPerformanceCard, nameof(BladeCustomPerformanceControls), vm => vm.Blade.CustomPerformanceVisibility == Visibility.Visible);
        LoadWhenVisible(BladeLocalDimmingCard, nameof(BladeLocalDimmingControls), vm => vm.Blade.LocalDimmingVisibility == Visibility.Visible);
        LoadWhenVisible(BladeCpuPowerBoostCard, nameof(BladeCpuPowerBoostControls), vm => vm.Blade.CpuPowerBoostVisibility == Visibility.Visible);
        if (_preview) EnsureBladeDisplay();
        if (Host is null) return;
        RefreshAdvancedFeaturesVisibility();
        BladePowerModes.Initialize(Host);
        RefreshDedicatedGpuMode();
    }

    // The display card is below both performance editors. Scroll, Tab traversal and restored
    // offsets can all bring it into view; never depend on an idle callback to make it usable.
    private void BladeDisplayViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (args.EffectiveViewport.Bottom >= -64) EnsureBladeDisplay();
    }

    private void EnsureBladeDisplay()
    {
        if (BladeDisplaySettingsContent is not null) return;
        BladeInternalDisplayCard.EffectiveViewportChanged -= BladeDisplayViewportChanged;
        LoadBladeContent(nameof(BladeDisplaySettingsContent));
        BladeInternalDisplayCard.MinHeight = 0;
        LoadWhenVisible(BladeNativeModeCard, nameof(BladeNativeModeControls), vm => vm.Blade.NativeDisplayModeVisibility == Visibility.Visible);
    }

    private bool CanReleasePanels() => IsEnabled && DataContext is not MainViewModel { IsBusy: true } and not MainViewModel { RazerDrivers.IsBusy: true } &&
        _mouseApplyQueue.WhenIdle.IsCompleted && _activeLightingColorFlyout is null &&
        !_gpuModeBusy && _gpuModeRefreshTask is not { IsCompleted: false } && !_bladeBrightnessPointerActive &&
        !_touchpadToggleInFlight && !_bladeLightingSettingsInFlight && !_bladeFnKeyApplyInFlight &&
        _gamepadCalibrationTimer is not { IsEnabled: true } && !_gamepadCalibrationTickInFlight && _devicePoll is null;

    private bool HasPanelDraft(FrameworkElement body) =>
        body == DeviceGroupPerformance && (BladePowerModes.HasDraft || GpuRecovery?.HasDraft == true) ||
        body == HidKeyEditor && HidMapping.DataContext is RazerHidMappingViewModel { IsBusy: true } ||
        body == KeyboardKeyEditor && KeyboardMapping.DataContext is RazerHidMappingViewModel { IsBusy: true } ||
        body == KeyboardDeadZone && body.DataContext is KeyboardAnalogViewModel { IsBusy: true };

    private void UnloadDeviceCard(FrameworkElement body)
    {
        // The shell can return to the same device without another SelectDevice call.
        if (!_panelCache.Visible) _idleScrollOffset ??= PageScrollViewer.VerticalOffset;
        if (body == HidDpiStagesAutoApply) _hidDpiStagesApply = null!;
        if (body == BleDpiStagesAutoApply) _bleDpiStagesApply = null!;
        if (body == RazerHidLightingSettingsGroup) _hidEffect = null!;
        if (body == RazerHidKrakenPanel) _krakenEffect = null!;
        if (body == DeviceGroupLighting) _bladeEffect = null!;
        // The XAML compiler also disconnects the nested names, event handlers and x:Bind targets.
        UnloadObject(body);
    }
}
