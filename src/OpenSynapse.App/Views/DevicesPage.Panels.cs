using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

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
        InitializePresetLighting(route);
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
            case "blade":
                InitializeBladePanel();
                break;
        }
        if (route is "blade" or "razer-hid" or "kraken") UpdateRecentLightingColorVisibility();
        _loadedPanels.Add(route, panel);
        if (Host is not null)
        {
            Localized.RefreshTree(panel);
            InitializeDeviceSections();
        }
        return panel;
    }

    private void InitializeBladePanel()
    {
        GpuModeStatusText.Text = AppStrings.Text("GpuModeReading");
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
        if (Host is null) return;
        CpuPowerEditor.Lifetime = Lifetime;
        ProfileShortcuts.Host = Host;
        GpuRecovery.Initialize(Host);
        RefreshAdvancedFeaturesVisibility();
        SyncBladeComboSelections();
        SyncTouchpadToggle();
        ViewModel.Blade.RefreshTouchpadState();
        ViewModel.Blade.PropertyChanged += BladeFanTelemetryChanged;
        _bladeFanTelemetryHooked = true;
    }
}
