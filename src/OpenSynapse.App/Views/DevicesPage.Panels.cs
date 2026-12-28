using Microsoft.UI.Xaml;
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
        ["razer-hid"] = nameof(RazerHidDevicePanel),
        ["blade"] = nameof(BladeDevicePanel),
    };

    private readonly Dictionary<string, FrameworkElement> _loadedPanels = new();
    private string _deviceRoute = string.Empty;
    private string _sectionContext = string.Empty;

    private FrameworkElement EnsureDevicePanel(string route)
    {
        if (_loadedPanels.TryGetValue(route, out var existing)) return existing;

        // FindName materializes this x:Load subtree. Keep it for pending edits and later visits.
        var panel = (FrameworkElement)FindName(PanelNames[route]);
        if (route != "blade") InitializePresetLighting(route);
        switch (route)
        {
            case "razer-hid":
                InitializeMouseAutoApply();
                InitializeHidKeyboardAutoApply();
                ObserveTriggerEditor(HidTriggers);
                HidDpiStagesAutoApply.DataContextChanged += (_, _) => QueueTriggerRefresh();
                if (Host is not null)
                {
                    ApplicationRulesPanel.Host = Host;
                    ApplicationRulesPanel.DataContext = ViewModel.DeviceRules;
                }
                break;
            case "keyboard":
                InitializeKeyboardAutoApply();
                ObserveTriggerEditor(KeyboardTriggers);
                if (Host is not null) KeyboardOledContentPanel.InitializePicker = Host.InitializePicker;
                break;
            case "ble":
                InitializeBleAutoApply();
                BleDpiAutoApply.DataContextChanged += (_, _) => QueueTriggerRefresh();
                break;
            case "headsetaudio" when Host is not null:
                HeadsetAudioPanel.Attach(ViewModel.Accessories, Lifetime);
                HeadsetAudioPanel.Host = Host;
                break;
        }
        if (route is "razer-hid" or "kraken") UpdateRecentLightingColorVisibility();
        if (Host is not null)
        {
            Localized.RefreshTree(panel);
            InitializeDeviceSections();
        }
        if (route == "blade") InitializeBladePanel();
        _loadedPanels.Add(route, panel);
        return panel;
    }

    // PageSections moves only the lightweight hosts. Realize each bound tree in its final parent once.
    private void LoadBladeContent(string name) => Localized.RefreshTree((FrameworkElement)FindName(name));

    private void InitializeBladePanel()
    {
        FindName(nameof(DeviceGroupPerformance));
        // This label is the only literal fallback in the performance section that can overwrite its UID.
        Localized.Refresh(BladeCpuPowerBoostLabel);
        GpuModeStatusText.Text = AppStrings.Text("GpuModeReading");
        if (Host is null) return;
        GpuRecovery.Initialize(Host);
        RefreshAdvancedFeaturesVisibility();
        ViewModel.Blade.RefreshTouchpadState();
        ViewModel.Blade.PropertyChanged += BladeFanTelemetryChanged;
    }

    private void EnsureBladeSection(string key)
    {
        switch (key)
        {
            case nameof(DeviceGroupKeys) when DeviceGroupKeys is null:
                LoadBladeContent(key);
                if (Host is null) break;
                ProfileShortcuts.Host = Host;
                ProfileShortcuts.InitializeBehaviorSettingsUi();
                SyncTouchpadToggle();
                break;
            case nameof(DeviceGroupLighting) when DeviceGroupLighting is null:
                LoadBladeContent(key);
                InitializePresetLighting("blade");
                BladeBrightnessSlider.AddHandler(PointerPressedEvent, new PointerEventHandler(BladeBrightnessPointerPressed), true);
                BladeBrightnessSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler(BladeBrightnessPointerReleased), true);
                BladeBrightnessSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(BladeBrightnessPointerCaptureLost), true);
                UpdateRecentLightingColorVisibility();
                SyncBladeComboSelections();
                break;
            case nameof(DeviceGroupPower) when DeviceGroupPower is null:
                LoadBladeContent(key);
                SyncBladeComboSelections();
                break;
            case nameof(DeviceGroupOther) when DeviceGroupOther is null:
                LoadBladeContent(key);
                if (DataContext is MainViewModel) ArrangeBladeAuxCards();
                break;
            case "DeviceGroupThx":
                if (BladeThxAudio is null) LoadBladeContent(nameof(BladeThxAudio));
                if (Host is not null) _ = ViewModel.ThxAudio.EnsureLoadedAsync();
                break;
        }
    }
}
