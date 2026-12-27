using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    internal MainWindow Host { get; set; } = null!;

    internal bool IsBladePanelVisible => BladeDevicePanel.Visibility == Visibility.Visible;
    internal void ProfileShortcutsChanged(string? property) => ProfileShortcuts.OnViewModelPropertyChanged(property);
    internal void RefreshPowerModeLocalization() => BladePowerModes.Initialize(Host, force: true);
    private void ManageProfilesClick(object sender, RoutedEventArgs e) => Host.RequestNavigation("profiles");
    internal FrameworkElement IntroductionDeviceAnchor =>
        CurrentDeviceRoute() switch
        {
            "keyboard" => KeyboardControlsGrid.Visibility == Visibility.Visible
                ? KeyboardControlsGrid
                : KeyboardPanel,
            "razer-hid" => RazerHidControlsGrid.Visibility == Visibility.Visible
                ? RazerHidControlsGrid
                : RazerHidDevicePanel,
            "blade" => BladeIntroductionAnchor,
            _ => DeviceEmptyStateText,
        };
    internal FrameworkElement BladeIntroductionAnchor =>
        BladeIntroductionCard.Visibility == Visibility.Visible
            ? BladeIntroductionCard
            : BladeDevicePanel;
    internal FrameworkElement NoDevicesAnchor => DeviceEmptyStateText;

    internal void RevealIntroductionAnchor(FrameworkElement anchor)
    {
        foreach (var section in _deviceSections.Values) section.Reveal(anchor);
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host.LifetimeToken;
    private Task SuspendStudioLightingAsync() => Host.SuspendStudioLightingAsync();
    private bool _razerDriversRequested;
    private bool _bladeFanTelemetryHooked;
    private bool _syncingBladeCombos;
    private bool _syncingTouchpadToggle;
    private bool _liteMode;
    private readonly Dictionary<StackPanel, PageSections> _deviceSections = new();

    private void InitializeDeviceSections()
    {
        if (_deviceSections.Count > 0) return;
        foreach (var panel in new[] { RazerHidDevicePanel, KeyboardPanel, BladeDevicePanel, BlePanel, GamepadPanel })
        {
            if (panel == RazerHidDevicePanel) MoveFirmwareBelowOnboardProfiles(panel);
            var sections = new PageSections(panel,
                panel == RazerHidDevicePanel || panel == BlePanel
                    ? "DeviceGroupDpi" : "DeviceGroupPerformance");
            _deviceSections[panel] = sections;
            sections.SelectionChanged += key =>
            {
                if (key == "DeviceGroupDpi" || key == "DeviceGroupKeys" && (panel == KeyboardPanel || panel == RazerHidDevicePanel)) QueueTriggerRefresh();
                if (key == "DeviceGroupThx" && panel == BladeDevicePanel) _ = ViewModel.ThxAudio.EnsureLoadedAsync();
            };
        }
    }

    internal void MoveFirmwareBelowOnboardProfiles(StackPanel panel)
    {
        var onboardIndex = panel.Children.IndexOf(KeyboardMappingOnboardCard);
        var firmwareIndex = panel.Children.IndexOf(HidPeripheralFirmwarePanel);
        if (onboardIndex < 0 || firmwareIndex < 0 || firmwareIndex == onboardIndex + 1) return;
        panel.Children.Remove(HidPeripheralFirmwarePanel);
        panel.Children.Insert(panel.Children.IndexOf(KeyboardMappingOnboardCard) + 1, HidPeripheralFirmwarePanel);
    }

    public DevicesPage()
    {
        InitializeComponent();
        InitializeMouseAutoApply();
        InitializeKeyboardAutoApply();
        InitializePresetLighting();
        Loading += (_, _) => InitializeDeviceSections();
        GpuModeStatusText.Text = AppStrings.Text("GpuModeReading");
        Loaded += DevicesPageLoaded;
        InitializeDevicePolling();
        RegisterPropertyChangedCallback(UIElement.VisibilityProperty, DevicesPageVisibilityChanged);
        BladeBrightnessSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(BladeBrightnessPointerPressed),
            handledEventsToo: true);
        BladeBrightnessSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(BladeBrightnessPointerReleased),
            handledEventsToo: true);
        BladeBrightnessSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(BladeBrightnessPointerCaptureLost),
            handledEventsToo: true);
        Microsoft.Win32.SystemEvents.PowerModeChanged += SystemPowerModeChanged;
    }

    private async void DevicesPageLoaded(object sender, RoutedEventArgs e)
    {
        CpuPowerEditor.Lifetime = Lifetime;
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        SyncTouchpadToggle();
        InitializeDeviceSections();
        Host.UpdatePerformanceSamplingState();
        viewModel.Blade.RefreshTouchpadState();
        HeadsetAudioPanel.Attach(viewModel.Accessories, Lifetime);
        HeadsetAudioPanel.Host = Host;
        // The OLED upload picker needs the main window handle; without it the file
        // dialog opens unowned and the keyboard page can lose its selection.
        KeyboardOledContentPanel.InitializePicker = Host.InitializePicker;

        if (!_bladeFanTelemetryHooked)
        {
            _bladeFanTelemetryHooked = true;
            viewModel.Blade.PropertyChanged += BladeFanTelemetryChanged;
        }

        Host.UpdatePerformanceSamplingState();
        viewModel.Blade.RefreshTouchpadState();
        ApplicationRulesPanel.Host = Host;
        ProfileShortcuts.Host = Host;
        BladePowerModes.Initialize(Host);
        GpuRecovery.Initialize(Host);
        ApplicationRulesPanel.DataContext = viewModel.DeviceRules;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded) SyncApplicationRules(viewModel);
        });

        if (_razerDriversRequested)
        {
            return;
        }

        _razerDriversRequested = true;
        await viewModel.RazerDrivers.RefreshAsync(Lifetime);
    }

    private void DevicesPageVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (Visibility != Visibility.Visible && DataContext is MainViewModel hiddenModel)
        {
            _ = hiddenModel.RazerHid.SelectedDevice?.CancelSurfaceCalibrationAsync();
            hiddenModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();
        }
        if (Visibility != Visibility.Visible) _restoreHeadsetPanel = false;
        if (Visibility != Visibility.Visible || Host is null ||
            DataContext is not MainViewModel viewModel)
        {
            return;
        }

        ApplicationRulesPanel.Host = Host;
        ApplicationRulesPanel.DataContext = viewModel.DeviceRules;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded) SyncApplicationRules(viewModel);
        });
        // A rescan can replace the selected device while this page is hidden;
        // refresh the lighting controls now that they are visible again.
        _ = ReloadSelectedRazerHidLightingAsync();
        QueueChromaLightingSync();
    }

    private void SyncApplicationRules(MainViewModel viewModel)
    {
        if (viewModel.RazerHid.SelectedDevice is not { } selected) return;
        viewModel.DeviceRules.Select(new DeviceBindingKey(
            RazerHidDeviceDefinition.VendorId,
            selected.Connection.Definition.ProductId,
            selected.Connection.InstanceId));
        ApplicationRulesPanel.BindDeviceRules();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.Refresh.RefreshDevicesAsync(Lifetime);
            await ViewModel.RazerDrivers.RefreshAsync(Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // An async void handler must not take the window down for one failed probe.
            ViewModel.ReportApplicationError(
                AppStrings.FormatText("LabeledError",
                    AppStrings.Text("Loc_B2441B64DA.Content"), exception.Message));
        }
    }

    private async void InstallRazerDriversClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RazerDrivers.InstallAsync(Lifetime);
            await ViewModel.Refresh.RefreshDevicesAsync(Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ViewModel.ReportApplicationError(
                AppStrings.FormatText("LabeledError",
                    AppStrings.Text("Loc_B2441B64DA.Content"), exception.Message));
        }
    }

    private int _deviceSelectionRevision;
    private bool _restoreHeadsetPanel;

    internal void SelectDevice(string device)
    {
        _deviceSelectionRevision++;
        _restoreHeadsetPanel = false;
        if (_liteMode && device == "blade")
        {
            device = "none";
        }
        if (device == "blade" &&
            !ViewModel.CurrentDeviceDescriptors.Any(item =>
                DeviceProtocolFamilies.IsBlade(item.ProtocolFamily)))
        {
            // Without a Blade descriptor, stay on the overview instead of jumping to another device.
            device = "none";
        }
        if (device == "coolingpad" && !ViewModel.CoolingPad.IsConnected)
        {
            device = "none";
        }
        if (device == "kiyo" && !ViewModel.Kiyo.IsConnected)
        {
            device = "none";
        }
        BladeDevicePanel.Visibility = device == "blade" ? Visibility.Visible : Visibility.Collapsed;
        ProfileContextCard.Visibility = device != "none" && ViewModel.Profiles.CanDeleteProfile
            ? Visibility.Visible : Visibility.Collapsed;
        ProfileShortcuts.Visibility = device == "blade" ? Visibility.Visible : Visibility.Collapsed;
        if (device == "blade")
        {
            ProfileShortcuts.InitializeBehaviorSettingsUi();
            BladePowerModes.Initialize(Host);
        }
            UpdateBladeSensorPrompt();
        if (device == "blade")
        {
            ArrangeBladeAuxCards();
        }
        if (device != "razer-hid") _ = ViewModel.RazerHid.SelectedDevice?.CancelSurfaceCalibrationAsync();
        if (device != "keyboard") ViewModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();
        RazerHidDevicePanel.Visibility = device == "razer-hid" ? Visibility.Visible : Visibility.Collapsed;
        RazerHidKrakenPanel.Visibility = device == "kraken" ? Visibility.Visible : Visibility.Collapsed;
        BlackSharkPanel.Visibility = device == "blackshark" ? Visibility.Visible : Visibility.Collapsed;
        HeadsetAudioPanel.Visibility = device == "headsetaudio" ? Visibility.Visible : Visibility.Collapsed;
        KeyboardPanel.Visibility = device == "keyboard" ? Visibility.Visible : Visibility.Collapsed;
        GamepadPanel.Visibility = device == "gamepad" ? Visibility.Visible : Visibility.Collapsed;
        CoolingPadPanel.Visibility = device == "coolingpad" ? Visibility.Visible : Visibility.Collapsed;
        ChromaPanel.Visibility = device == "chroma" ? Visibility.Visible : Visibility.Collapsed;
        IotPanel.Visibility = device == "iot" ? Visibility.Visible : Visibility.Collapsed;
        // The Chroma panel doubles as the lighting card under a native device that
        // has no lighting zone; its own header would repeat the native one.
        ChromaHeaderGrid.Visibility = device == "chroma" ? Visibility.Visible : Visibility.Collapsed;
        BlePanel.Visibility = device == "ble" ? Visibility.Visible : Visibility.Collapsed;
        AwBleHeadsetPanel.Visibility = device == "awbleheadset" ? Visibility.Visible : Visibility.Collapsed;
        ApBleHeadsetPanel.Visibility = device == "apbleheadset" ? Visibility.Visible : Visibility.Collapsed;
        KiyoPanel.Visibility = device == "kiyo" ? Visibility.Visible : Visibility.Collapsed;
        HuePanel.Visibility = device == "hue" ? Visibility.Visible : Visibility.Collapsed;
        if (device == "blade")
        {
            RefreshDedicatedGpuMode();
            _ = EnsureDisplayColorCalibrationAsync();
        }
    }

    // shortcut: DevicesPage partials outside this change still call these; remove the callers with the methods.
    internal void UpdateDeviceSelector(string device) { }

    internal void RefreshSelectorHighlight() { }

    internal string CurrentDeviceRoute() =>
        RazerHidKrakenPanel.Visibility == Visibility.Visible ? "kraken" :
        BlackSharkPanel.Visibility == Visibility.Visible ? "blackshark" :
        RazerHidDevicePanel.Visibility == Visibility.Visible ? "razer-hid" :
        HeadsetAudioPanel.Visibility == Visibility.Visible ? "headsetaudio" :
        KeyboardPanel.Visibility == Visibility.Visible ? "keyboard" :
        GamepadPanel.Visibility == Visibility.Visible ? "gamepad" :
        CoolingPadPanel.Visibility == Visibility.Visible ? "coolingpad" :
        KiyoPanel.Visibility == Visibility.Visible ? "kiyo" :
        ChromaPanel.Visibility == Visibility.Visible ? "chroma" :
        IotPanel.Visibility == Visibility.Visible ? "iot" :
        BlePanel.Visibility == Visibility.Visible ? "ble" :
        AwBleHeadsetPanel.Visibility == Visibility.Visible ? "awbleheadset" :
        ApBleHeadsetPanel.Visibility == Visibility.Visible ? "apbleheadset" :
        HuePanel.Visibility == Visibility.Visible ? "hue" :
        BladeDevicePanel.Visibility == Visibility.Visible ? "blade" :
        string.Empty;

    internal void OnViewModelPropertyChanged(string? propertyName)
    {
        if (propertyName is nameof(RazerHidWorkspace.SelectedDevice) or
            nameof(MainViewModel.ConnectedDevices) or nameof(UsbAccessoriesWorkspace.SelectedChroma))
        {
            QueueChromaLightingSync();
        }
        if (propertyName == nameof(ProfilesWorkspace.CanDeleteProfile))
            ProfileContextCard.Visibility = ViewModel.Profiles.CanDeleteProfile && CurrentDeviceRoute().Length > 0
                ? Visibility.Visible : Visibility.Collapsed;
        if (propertyName is nameof(BladeWorkspace.ChargeLimitIndex)
            or nameof(BladeWorkspace.LightingModeIndex)
            or nameof(BladeWorkspace.LightingRenderModeIndex)
            or nameof(BladeWorkspace.WaveDirectionIndex)
            or nameof(BladeWorkspace.ReactiveSpeedIndex)
            or nameof(BladeWorkspace.StarlightSpeedIndex)
            or nameof(BladeWorkspace.StarlightColorModeIndex)
            or nameof(BladeWorkspace.AnimationSpeedIndex)
            or nameof(BladeWorkspace.LogoIndex)
            or nameof(BladeWorkspace.LightingModeOptions))
        {
            if (_activeLightingColorFlyout is not null)
            {
                // Rebuilding the effect combos steals focus from an open color
                // flyout and WinUI light-dismisses it.
                _syncBladeCombosAfterColorFlyout = true;
            }
            else
            {
                DispatcherQueue.TryEnqueue(SyncBladeComboSelections);
            }
        }
        if (propertyName == nameof(BladeWorkspace.TouchpadEnabled))
        {
            DispatcherQueue.TryEnqueue(SyncTouchpadToggle);
        }
        if (propertyName == nameof(BladeWorkspace.GpuModeState) &&
            ViewModel.Blade.GpuModeState is { } gpuModeState)
        {
            DispatcherQueue.TryEnqueue(() => ApplyGpuModeState(gpuModeState));
        }
        if (propertyName == nameof(MainViewModel.ConnectedDevices) &&
            !ViewModel.CoolingPad.IsConnected &&
            CoolingPadPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(MainViewModel.ConnectedDevices) &&
            !ViewModel.Kiyo.IsConnected &&
            KiyoPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(MainViewModel.ConnectedDevices))
        {
            // Hue is created lazily; read it on the UI thread so its brushes stay
            // on the thread that owns the XAML objects.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ViewModel.Hue.IsConfigured &&
                    HuePanel.Visibility == Visibility.Visible)
                {
                    SelectDevice("none");
                }
            });
        }
        if (propertyName == nameof(RazerHidWorkspace.SelectedDevice) &&
            ViewModel.RazerHid.SelectedDevice is null &&
            RazerHidDevicePanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("blade"));
        }
        else if (propertyName == nameof(RazerHidWorkspace.SelectedDevice) &&
            RazerHidDevicePanel.Visibility == Visibility.Visible)
        {
            SyncApplicationRules(ViewModel);
        }
        if (propertyName == nameof(UsbAccessoriesWorkspace.SelectedHeadsetAudio))
        {
            var revision = _deviceSelectionRevision;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (revision != _deviceSelectionRevision) return;
                if (ViewModel.Accessories.SelectedHeadsetAudio is null &&
                    HeadsetAudioPanel.Visibility == Visibility.Visible)
                {
                    SelectDevice("none");
                    _restoreHeadsetPanel = Visibility == Visibility.Visible;
                }
                else if (ViewModel.Accessories.SelectedHeadsetAudio is not null)
                {
                    if (_restoreHeadsetPanel && Visibility == Visibility.Visible) SelectDevice("headsetaudio");
                }
            });
        }
        if (propertyName == nameof(UsbAccessoriesWorkspace.SelectedKeyboard) &&
            ViewModel.Accessories.SelectedKeyboard is null &&
            KeyboardPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(UsbAccessoriesWorkspace.SelectedGamepad) &&
            ViewModel.Accessories.SelectedGamepad is null &&
            GamepadPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(UsbAccessoriesWorkspace.SelectedChroma) &&
            ViewModel.Accessories.SelectedChroma is null &&
            RazerHidDevicePanel.Visibility != Visibility.Visible &&
            ChromaPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(MainViewModel.SelectedBle) &&
            ViewModel.SelectedBle is null &&
            BlePanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(MainViewModel.SelectedAwBleHeadset) &&
            ViewModel.SelectedAwBleHeadset is null &&
            AwBleHeadsetPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(MainViewModel.SelectedApBleHeadset) &&
            ViewModel.SelectedApBleHeadset is null &&
            ApBleHeadsetPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("none"));
        }
        if (propertyName == nameof(RazerHidWorkspace.SelectedKraken) &&
            ViewModel.RazerHid.SelectedKraken is null &&
            RazerHidKrakenPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("blade"));
        }
        if (propertyName == nameof(MainViewModel.SelectedBlackShark) &&
            ViewModel.SelectedBlackShark is null &&
            BlackSharkPanel.Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(() => SelectDevice("blade"));
        }
        if (propertyName is nameof(BladeWorkspace.GamingModeVisibility)
            or nameof(BladeWorkspace.CanSetStartupAnimation)
            or nameof(BladeWorkspace.CanSetOneTimeFullCharge))
        {
            DispatcherQueue.TryEnqueue(ArrangeBladeAuxCards);
        }
    }

    internal async Task ShowDeviceAsync(object? source)
    {
        InitializeDeviceSections();
        var context = source is null ? CurrentDeviceRoute() : MainViewModel.DeviceSourceIdentity(source, CurrentDeviceRoute());
        foreach (var (panel, sections) in _deviceSections)
            sections.SetContext(context);
        await SelectDeviceSourceAsync(source);
        if (CurrentDeviceRoute() != "razer-hid") ViewModel.DeviceRules.Select(null);
    }

    internal void ScrollToTop() => PageScrollViewer.ChangeView(
        0, 0, null, disableAnimation: true);

    internal double ScrollOffset => PageScrollViewer.VerticalOffset;

    internal void SetDeviceHeader(ConnectedDeviceRowViewModel? device)
    {
        DeviceHeader.DataContext = device;
        DeviceHeader.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        DeviceEmptyHeader.Visibility = device is null ? Visibility.Visible : Visibility.Collapsed;
        if (device is null) return;
        var statusPath = CurrentDeviceRoute() switch
        {
            "blade" => "Blade.ProtocolText",
            "hue" => "Hue.DeviceStatusText",
            "razer-hid" => "RazerHid.SelectedDevice.StatusText",
            "kraken" => "RazerHid.SelectedKraken.StatusText",
            "blackshark" => "SelectedBlackShark.StatusText",
            "headsetaudio" => "Accessories.SelectedHeadsetAudio.StatusText",
            "keyboard" => "Accessories.SelectedKeyboard.StatusText",
            "gamepad" => "Accessories.SelectedGamepad.StatusText",
            "coolingpad" => "CoolingPad.StatusText",
            "kiyo" => null,
            "chroma" => "Accessories.SelectedChroma.StatusText",
            "ble" => null,
            "awbleheadset" => null,
            "apbleheadset" => null,
            _ => null,
        };
        DeviceHeader.BindStatus(statusPath is null ? device : ViewModel, statusPath ?? nameof(device.Access));
    }

    internal void RestoreScrollOffset(double offset)
    {
        if (offset <= 0)
        {
            ScrollToTop();
            return;
        }
        PageScrollViewer.UpdateLayout();
        PageScrollViewer.ChangeView(0, Math.Clamp(offset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
    }

    internal void SetLiteMode(bool liteMode)
    {
        _liteMode = liteMode;
        if (liteMode)
        {
            BladeDevicePanel.Visibility = Visibility.Collapsed;
            AdvancedFeaturesPanel.Visibility = Visibility.Collapsed;
        }
    }

    internal void Shutdown()
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= SystemPowerModeChanged;
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }
        viewModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();

        if (_bladeFanTelemetryHooked)
        {
            _bladeFanTelemetryHooked = false;
            viewModel.Blade.PropertyChanged -= BladeFanTelemetryChanged;
        }
    }

    internal void SyncBladeComboSelections()
    {
        if (DataContext is not MainViewModel viewModel || _syncingBladeCombos)
        {
            return;
        }
        _syncingBladeCombos = true;
        try
        {
            SetComboItems(ChargeLimitCombo, viewModel.Blade.ChargeLimitOptions);
            SetComboItems(LightingEffectCombo, viewModel.Blade.LightingModeOptions);
            SetComboItems(LogoModeCombo, viewModel.Blade.LogoOptions);
            ChargeLimitCombo.SelectedIndex = viewModel.Blade.ChargeLimitIndex;
            LightingEffectCombo.SelectedIndex = viewModel.Blade.LightingModeIndex;
            LogoModeCombo.SelectedIndex = viewModel.Blade.LogoIndex;
            SetSelectedIndex(LightingRenderModeCombo, viewModel.Blade.LightingRenderModeIndex, 2);
            SetSelectedIndex(WaveDirectionCombo, viewModel.Blade.WaveDirectionIndex, 2);
            SetSelectedIndex(ReactiveSpeedCombo, viewModel.Blade.ReactiveSpeedIndex,
                viewModel.Blade.ReactiveSpeedOptions.Count);
            SetSelectedIndex(StarlightSpeedCombo, viewModel.Blade.StarlightSpeedIndex,
                viewModel.Blade.StarlightSpeedOptions.Count);
            SetSelectedIndex(StarlightColorModeCombo, viewModel.Blade.StarlightColorModeIndex,
                viewModel.Blade.StarlightColorModeOptions.Count);
            SetSelectedIndex(AnimationSpeedCombo, viewModel.Blade.AnimationSpeedIndex,
                viewModel.Blade.AnimationSpeedOptions.Count);
        }
        finally
        {
            _syncingBladeCombos = false;
        }

        static void SetComboItems(ComboBox combo, IReadOnlyList<string> options)
        {
            if (!combo.Items.Cast<object>().Select(item => item as string).SequenceEqual(options))
            {
                combo.ItemsSource = options;
            }
        }

        static void SetSelectedIndex(ComboBox combo, int index, int count) =>
            combo.SelectedIndex = index >= 0 && index < count ? index : 0;
    }

    internal void SyncTouchpadToggle()
    {
        if (DataContext is not MainViewModel viewModel || _syncingTouchpadToggle)
        {
            return;
        }
        _syncingTouchpadToggle = true;
        try
        {
            TouchpadToggle.IsOn = viewModel.Blade.TouchpadEnabled;
        }
        finally
        {
            _syncingTouchpadToggle = false;
        }
    }

    private void UpdateBladeSensorPrompt() =>
        BladeSensorPromptCard.Visibility =
            OpenSynapse.Windows.Devices.PawnIoAvailability.IsInstalled
                ? Visibility.Collapsed
                : Visibility.Visible;

    internal void RefreshAdvancedFeaturesVisibility() =>
        AdvancedFeaturesPanel.Visibility = !_liteMode && Host.BehaviorSettings.AdvancedFeaturesEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

    internal void CenterOn(FrameworkElement target)
    {
        var targetTop = target.TransformToVisual(PageScrollViewer)
            .TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y +
            PageScrollViewer.VerticalOffset;
        var centeredOffset = targetTop -
            Math.Max(0, (PageScrollViewer.ViewportHeight - target.ActualHeight) / 2);
        PageScrollViewer.ChangeView(
            PageScrollViewer.HorizontalOffset,
            Math.Clamp(centeredOffset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
    }
}
