using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private async void CoolingPadRefreshClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.CoolingPad.RefreshWithFanDiagnosticsAsync(Lifetime);
        if (!ViewModel.CoolingPad.IsConnected)
        {
            SelectDevice("none");
        }
    }

    private async void CoolingPadApplyClick(object sender, RoutedEventArgs e)
    {
        var pad = ViewModel.CoolingPad;
        var lifetime = Lifetime;
        try
        {
            if (pad.SelectedFanControlIndex == 1) await pad.ApplyCurveAsync(lifetime);
            else if (pad.CanApplyFixedMode) await pad.ApplyFixedModeAsync(lifetime);
            else await pad.ApplyAsync(lifetime);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private void CoolingPadPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } &&
            int.TryParse(tag, out var index))
        {
            ViewModel.CoolingPad.SelectedFixedModeIndex = index;
        }
    }

}
