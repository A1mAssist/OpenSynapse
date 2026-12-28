using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    internal MainWindow Host { get; set; } = null!;

    internal bool IsBladePanelVisible => _deviceRoute == "blade";
    internal void ProfileShortcutsChanged(string? property) => ProfileShortcuts?.OnViewModelPropertyChanged(property);
    internal void RefreshPowerModeLocalization()
    {
        if (Host is not null) BladePowerModes?.Initialize(Host, force: true);
        QueueBladeComboSync();
    }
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
    internal FrameworkElement BladeIntroductionAnchor
    {
        get
        {
            if (BladeDevicePanel is not null && _deviceSections.TryGetValue(BladeDevicePanel, out var sections))
                sections.Select(nameof(DeviceGroupPerformance), remember: false);
            return BladeIntroductionCard?.Visibility == Visibility.Visible
                ? BladeIntroductionCard : BladeDevicePanel ?? (FrameworkElement)DeviceEmptyStateText;
        }
    }
    internal FrameworkElement NoDevicesAnchor => DeviceEmptyStateText;

    internal void RevealIntroductionAnchor(FrameworkElement anchor)
    {
        foreach (var section in _deviceSections.Values) section.Reveal(anchor);
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host?.LifetimeToken ?? default;
    private Task SuspendStudioLightingAsync() => Host.SuspendStudioLightingAsync();
    private bool _razerDriversRequested;
    private bool _syncingBladeCombos;
    private bool _syncingTouchpadToggle;
    private bool _liteMode;
    private readonly Dictionary<StackPanel, PageSections> _deviceSections = new();

    private void InitializeDeviceSections()
    {
        foreach (var panel in new[] { RazerHidDevicePanel, KeyboardPanel, BladeDevicePanel, BlePanel, GamepadPanel })
        {
            if (panel is null || _deviceSections.ContainsKey(panel)) continue;
            if (panel == RazerHidDevicePanel) MoveFirmwareBelowOnboardProfiles(panel);
            var sections = new PageSections(panel,
                panel == RazerHidDevicePanel || panel == BlePanel ? "DeviceGroupDpi" : "DeviceGroupPerformance",
                _preview ? null : LoadDeviceCard, Host?.DeviceSectionPreferences, _preview ? null : _panelCache);
            _deviceSections[panel] = sections;
            sections.SelectionChanged += key =>
            {
                if (key == "DeviceGroupDpi" || key == "DeviceGroupKeys" && (panel == KeyboardPanel || panel == RazerHidDevicePanel)) QueueTriggerRefresh();
            };
        }
    }

    internal void MoveFirmwareBelowOnboardProfiles(StackPanel panel)
    {
        var onboardIndex = panel.Children.IndexOf(KeyboardMappingOnboardCard);
        var firmwareIndex = panel.Children.IndexOf(HidFirmwareCard);
        if (onboardIndex < 0 || firmwareIndex < 0 || firmwareIndex == onboardIndex + 1) return;
        panel.Children.Remove(HidFirmwareCard);
        panel.Children.Insert(panel.Children.IndexOf(KeyboardMappingOnboardCard) + 1, HidFirmwareCard);
    }

    // Standalone preview callers extract named controls without navigating the shell.
    private readonly bool _preview;
    public DevicesPage() : this(null)
    {
        _preview = true;
        foreach (var route in PanelNames.Keys) EnsureDevicePanel(route);
        FindName(nameof(AdvancedFeaturesPanel));
        FindName(nameof(BladeColorControls));
    }

    internal DevicesPage(MainWindow? host)
    {
        Host = host!;
        _panelCache = new(DispatcherQueue, CanReleasePanels, HasPanelDraft, UnloadDeviceCard, () => Host?.ReleaseInactiveDevicesPage(this));
        InitializeComponent();
        LoadWhenVisible(RazerDriversCard, nameof(RazerDriversContent), vm => vm.RazerDrivers.HasMissing);
        LoadWhenVisible(ProfileContextCard, nameof(ProfileContextContent), _ => ProfileContextCard.Visibility == Visibility.Visible);
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == global::Windows.System.VirtualKey.Tab && IsBladePanelVisible &&
                _deviceSections[BladeDevicePanel].Selected == nameof(DeviceGroupPerformance)) EnsureBladeDisplay();
        };
        Loaded += DevicesPageLoaded;
        InitializeDevicePolling();
        RegisterPropertyChangedCallback(UIElement.VisibilityProperty, DevicesPageVisibilityChanged);
        Microsoft.Win32.SystemEvents.PowerModeChanged += SystemPowerModeChanged;
    }

    private async void DevicesPageLoaded(object sender, RoutedEventArgs e)
    {
        if (Host is null || DataContext is not MainViewModel viewModel) return;
        Host.UpdatePerformanceSamplingState();
        if (_razerDriversRequested) return;
        _razerDriversRequested = true;
        await viewModel.RazerDrivers.RefreshAsync(Lifetime);
    }

    private void DevicesPageVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        _panelCache.SetVisible(Visibility == Visibility.Visible);
        if (Visibility == Visibility.Visible && _loadedPanels.GetValueOrDefault(_deviceRoute) is StackPanel panel &&
            _deviceSections.TryGetValue(panel, out var sections))
        {
            sections.SetContext(_sectionContext);
            if (_idleScrollOffset is { } offset) RestoreScrollOffset(offset);
        }
        if (Visibility == Visibility.Visible) _idleScrollOffset = null;
        if (Visibility != Visibility.Visible && DataContext is MainViewModel hiddenModel)
        {
            _ = hiddenModel.RazerHid.SelectedDevice?.CancelSurfaceCalibrationAsync();
            hiddenModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();
        }
        if (Visibility != Visibility.Visible) _restoreHeadsetPanel = false;
        if (Visibility != Visibility.Visible || Host is null || _deviceRoute != "razer-hid" ||
            DataContext is not MainViewModel viewModel) return;
        SyncApplicationRules(viewModel);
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
        ApplicationRulesPanel?.BindDeviceRules();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(install: false);
    private async void InstallRazerDriversClick(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(install: true);

    private async Task RefreshDevicesAsync(bool install)
    {
        try
        {
            if (install) await ViewModel.RazerDrivers.InstallAsync(Lifetime);
            await ViewModel.Refresh.RefreshDevicesAsync(Lifetime);
            if (!install) await ViewModel.RazerDrivers.RefreshAsync(Lifetime);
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
        if (device == "blade" && (_liteMode || !ViewModel.CurrentDeviceDescriptors.Any(item =>
                DeviceProtocolFamilies.IsBlade(item.ProtocolFamily))) ||
            device == "coolingpad" && !ViewModel.CoolingPad.IsConnected ||
            device == "kiyo" && !ViewModel.Kiyo.IsConnected) device = "none";
        var hadPerformance = DeviceGroupPerformance is not null;
        var panel = device == "none" ? null : EnsureDevicePanel(device);
        if (_loadedPanels.TryGetValue(_deviceRoute, out var previous) && previous != panel)
            previous.Visibility = Visibility.Collapsed;
        if (ChromaPanel is not null && device != "chroma") ChromaPanel.Visibility = Visibility.Collapsed;
        _deviceRoute = panel is null ? string.Empty : device;
        if (panel is not null) panel.Visibility = Visibility.Visible;
        if (panel is StackPanel stack && _deviceSections.TryGetValue(stack, out var sections))
            sections.SetContext(_sectionContext);
        _panelCache.Update();
        if (device == "chroma") ChromaHeaderGrid.Visibility = Visibility.Visible;
        ProfileContextCard.Visibility = panel is not null && ViewModel.Profiles.CanDeleteProfile
            ? Visibility.Visible : Visibility.Collapsed;
        if (device != "razer-hid") _ = ViewModel.RazerHid.SelectedDevice?.CancelSurfaceCalibrationAsync();
        if (device != "keyboard") ViewModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();
        UpdateDevicePolling();
        if (device is "keyboard" or "razer-hid" or "ble") QueueTriggerRefresh();
        if (device == "blade" && Host is not null)
        {
            if (hadPerformance) { BladePowerModes.Initialize(Host); RefreshDedicatedGpuMode(); }
            ProfileShortcuts?.InitializeBehaviorSettingsUi();
            UpdateBladeSensorPrompt();
            if (BladeAuxCardsGrid is not null) ArrangeBladeAuxCards();
        }
    }

    // shortcut: DevicesPage partials outside this change still call these; remove the callers with the methods.
    internal void UpdateDeviceSelector(string device) { }

    internal void RefreshSelectorHighlight() { }

    internal string CurrentDeviceRoute() => _deviceRoute;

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
        if (ChargeLimitCombo is not null && propertyName == nameof(BladeWorkspace.ChargeLimitIndex) ||
            LightingEffectCombo is not null && propertyName is nameof(BladeWorkspace.LightingModeIndex)
            or nameof(BladeWorkspace.LightingRenderModeIndex)
            or nameof(BladeWorkspace.WaveDirectionIndex)
            or nameof(BladeWorkspace.ReactiveSpeedIndex)
            or nameof(BladeWorkspace.StarlightSpeedIndex)
            or nameof(BladeWorkspace.StarlightColorModeIndex)
            or nameof(BladeWorkspace.AnimationSpeedIndex)
            or nameof(BladeWorkspace.LogoIndex)
            or nameof(BladeWorkspace.LightingModeOptions))
            QueueBladeComboSync();
        if (TouchpadToggle is not null && propertyName == nameof(BladeWorkspace.TouchpadEnabled))
            DispatcherQueue.TryEnqueue(SyncTouchpadToggle);
        if (GpuModeCard is not null && propertyName == nameof(BladeWorkspace.GpuModeState) &&
            ViewModel.Blade.GpuModeState is { } gpuModeState)
        {
            DispatcherQueue.TryEnqueue(() => { if (GpuModeCard is not null) ApplyGpuModeState(gpuModeState); });
        }
        if (_deviceRoute == "razer-hid" && propertyName == nameof(RazerHidWorkspace.SelectedDevice) &&
            ViewModel.RazerHid.SelectedDevice is not null) SyncApplicationRules(ViewModel);
        bool Missing() => (_deviceRoute, propertyName) switch
        {
            ("coolingpad", nameof(MainViewModel.ConnectedDevices)) => !ViewModel.CoolingPad.IsConnected,
            ("kiyo", nameof(MainViewModel.ConnectedDevices)) => !ViewModel.Kiyo.IsConnected,
            ("razer-hid", nameof(RazerHidWorkspace.SelectedDevice)) => ViewModel.RazerHid.SelectedDevice is null,
            ("keyboard", nameof(UsbAccessoriesWorkspace.SelectedKeyboard)) => ViewModel.Accessories.SelectedKeyboard is null,
            ("gamepad", nameof(UsbAccessoriesWorkspace.SelectedGamepad)) => ViewModel.Accessories.SelectedGamepad is null,
            ("chroma", nameof(UsbAccessoriesWorkspace.SelectedChroma)) => ViewModel.Accessories.SelectedChroma is null,
            ("ble", nameof(MainViewModel.SelectedBle)) => ViewModel.SelectedBle is null,
            ("awbleheadset", nameof(MainViewModel.SelectedAwBleHeadset)) => ViewModel.SelectedAwBleHeadset is null,
            ("apbleheadset", nameof(MainViewModel.SelectedApBleHeadset)) => ViewModel.SelectedApBleHeadset is null,
            ("kraken", nameof(RazerHidWorkspace.SelectedKraken)) => ViewModel.RazerHid.SelectedKraken is null,
            ("blackshark", nameof(MainViewModel.SelectedBlackShark)) => ViewModel.SelectedBlackShark is null,
            _ => false,
        };
        if (Missing())
        {
            var revision = _deviceSelectionRevision;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (revision == _deviceSelectionRevision && Missing())
                    SelectDevice("none");
            });
        }
        if (propertyName == nameof(UsbAccessoriesWorkspace.SelectedHeadsetAudio))
        {
            var revision = _deviceSelectionRevision;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (revision != _deviceSelectionRevision) return;
                if (ViewModel.Accessories.SelectedHeadsetAudio is null &&
                    _deviceRoute == "headsetaudio")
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
        if (BladeAuxCardsGrid is not null && propertyName is nameof(BladeWorkspace.GamingModeVisibility)
            or nameof(BladeWorkspace.CanSetStartupAnimation)
            or nameof(BladeWorkspace.CanSetOneTimeFullCharge))
        {
            DispatcherQueue.TryEnqueue(() => { if (BladeAuxCardsGrid is not null) ArrangeBladeAuxCards(); });
        }
    }

    internal async Task ShowDeviceAsync(object? source)
    {
        _sectionContext = source is null ? _deviceRoute : MainViewModel.DeviceSourceIdentity(source, _deviceRoute);
        await SelectDeviceSourceAsync(source);
        if (CurrentDeviceRoute() != "razer-hid") ViewModel.DeviceRules.Select(null);
    }

    internal void ScrollToTop() => PageScrollViewer.ChangeView(
        0, 0, null, disableAnimation: true);

    private double? _idleScrollOffset;
    internal double ScrollOffset => _idleScrollOffset ?? PageScrollViewer.VerticalOffset;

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
        if (IsBladePanelVisible && _deviceSections[BladeDevicePanel].Selected == nameof(DeviceGroupPerformance)) EnsureBladeDisplay();
        PageScrollViewer.UpdateLayout();
        PageScrollViewer.ChangeView(0, Math.Clamp(offset, 0, PageScrollViewer.ScrollableHeight),
            null, disableAnimation: true);
    }

    internal void SetLiteMode(bool liteMode)
    {
        _liteMode = liteMode;
        if (liteMode && IsBladePanelVisible) SelectDevice("none");
        RefreshAdvancedFeaturesVisibility();
    }

    internal void Shutdown()
    {
        _panelCache.Stop();
        UpdateDevicePolling(false);
        Microsoft.Win32.SystemEvents.PowerModeChanged -= SystemPowerModeChanged;
        if (DataContext is not MainViewModel viewModel) return;
        viewModel.Accessories.SelectedKeyboard?.CancelOnboardMacroRecording();
        viewModel.Blade.PropertyChanged -= BladeFanTelemetryChanged;
    }

    private bool _bladeComboSyncQueued;

    private void QueueBladeComboSync()
    {
        if (_bladeComboSyncQueued || ChargeLimitCombo is null && LightingEffectCombo is null) return;
        // Rebuilding combos steals focus and dismisses an open color flyout.
        if (_activeLightingColorFlyout is not null)
        {
            _syncBladeCombosAfterColorFlyout = true;
            return;
        }
        _bladeComboSyncQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _bladeComboSyncQueued = false;
            SyncBladeComboSelections();
        });
    }

    private void SyncBladeComboSelections()
    {
        if (DataContext is not MainViewModel viewModel || _syncingBladeCombos) return;
        _syncingBladeCombos = true;
        try
        {
            if (ChargeLimitCombo is not null)
            {
                SetComboItems(ChargeLimitCombo, viewModel.Blade.ChargeLimitOptions);
                ChargeLimitCombo.SelectedIndex = viewModel.Blade.ChargeLimitIndex;
            }
            if (LightingEffectCombo is null) return;
            SetComboItems(LightingEffectCombo, viewModel.Blade.LightingModeOptions);
            SetComboItems(LogoModeCombo, viewModel.Blade.LogoOptions);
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
        if (TouchpadToggle is null || DataContext is not MainViewModel viewModel || _syncingTouchpadToggle) return;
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

    internal void RefreshAdvancedFeaturesVisibility()
    {
        if (DeviceGroupPerformance is null || Host is null) return;
        var show = !_liteMode && Host.BehaviorSettings.AdvancedFeaturesEnabled;
        if (show && AdvancedFeaturesPanel is null)
        {
            LoadBladeContent(nameof(AdvancedFeaturesPanel));
            CpuPowerEditor.Lifetime = Lifetime;
        }
        if (AdvancedFeaturesPanel is not null) AdvancedFeaturesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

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
