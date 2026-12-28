using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private async void CoolingPadPresetSelected(object? sender, int index)
    {
        if (CoolingPadGear.DataContext is RazerCoolingPadViewModel { CanApplyFixedMode: true } pad)
            await pad.SelectFixedPresetAsync(index, Lifetime);
    }

    private async void CoolingPadRefreshClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.CoolingPad.RefreshWithFanDiagnosticsAsync(Lifetime);
        if (!ViewModel.CoolingPad.IsConnected)
        {
            SelectDevice("none");
        }
    }
}
