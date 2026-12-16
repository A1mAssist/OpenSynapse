using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class InGamePollingPanel : UserControl
{
    public InGamePollingPanel() => InitializeComponent();

    private async void InGamePollingToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch
            {
                IsLoaded: true,
                DataContext: RazerHidDeviceViewModel device
            } toggle &&
            !device.IsBasicBusy &&
            !device.IsPollingBusy &&
            device.HasInGamePollingChange(
                toggle.IsOn,
                device.SelectedInGamePollingWiredRateIndex,
                device.SelectedInGamePollingWirelessRateIndex))
        {
            await device.ApplyInGamePollingAsync(
                toggle.IsOn,
                device.SelectedInGamePollingWiredRateIndex,
                device.SelectedInGamePollingWirelessRateIndex);
        }
    }

    private async void InGamePollingRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox
            {
                IsLoaded: true,
                SelectedIndex: >= 0,
                Tag: string channel,
                DataContext: RazerHidDeviceViewModel device
            } combo &&
            !device.IsBasicBusy &&
            !device.IsPollingBusy)
        {
            var wiredIndex = channel == "Wired"
                ? combo.SelectedIndex
                : device.SelectedInGamePollingWiredRateIndex;
            var wirelessIndex = channel == "Wireless"
                ? combo.SelectedIndex
                : device.SelectedInGamePollingWirelessRateIndex;
            if (device.HasInGamePollingChange(
                    device.InGamePollingEnabled,
                    wiredIndex,
                    wirelessIndex))
            {
                await device.ApplyInGamePollingAsync(
                    device.InGamePollingEnabled,
                    wiredIndex,
                    wirelessIndex);
            }
        }
    }
}
