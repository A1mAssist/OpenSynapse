using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private void CalibrationHelpClick(object? sender, EventArgs e) => Host.OpenHelpTopic("devices.mouse-calibration");

    private void DeviceHelpClick(object sender, RoutedEventArgs e) =>
        Host.OpenHelpTopic(CurrentDeviceRoute() switch
        {
            "blade" => "devices.blade-fan-gpu",
            "keyboard" => "devices.keyboard-mapping",
            "razer-hid" when _deviceSections.TryGetValue(RazerHidDevicePanel, out var section) &&
                section.Selected == "DeviceGroupKeys" => "macros.trigger-binding",
            "razer-hid" or "ble" => "devices.mouse-performance",
            "headsetaudio" or "kraken" or "blackshark" => "devices.headset-thx",
            _ => "getting-started.connect-device",
        });
    internal async Task FocusMappingAsync(MacroSoftwareBinding binding, Func<bool> isCurrent)
    {
        InitializeDeviceSections();
        var panel = CurrentDeviceRoute() switch
        {
            "keyboard" => KeyboardPanel,
            "ble" => BlePanel,
            "razer-hid" => RazerHidDevicePanel,
            _ => null,
        };
        if (panel is null) return;
        if (_deviceSections.TryGetValue(panel, out var sections)) sections.Select("DeviceGroupKeys");
        var mapping = CurrentDeviceRoute() switch
        {
            "keyboard" => ViewModel.Accessories.SelectedKeyboard?.Mapping,
            "ble" => ViewModel.SelectedBle?.Mapping,
            _ => ViewModel.RazerHid.SelectedDevice?.Mapping,
        };
        if (mapping is null) return;
        await mapping.FocusButtonAsync(binding.Layer, binding.ButtonId, Lifetime);
        if (!isCurrent()) return;
        var view = FindMapping(panel);
        if (view is null) return;
        view.ExpandEditor();
        view.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private static RazerMappingView? FindMapping(DependencyObject parent)
    {
        if (parent is RazerMappingView mapping) return mapping;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindMapping(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }
}
