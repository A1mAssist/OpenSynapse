using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private async void BladeColorExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (BladeColorControls is null) LoadBladeContent(nameof(BladeColorControls));
        await EnsureDisplayColorCalibrationAsync();
    }

    private async void BladeColorRefreshClick(object sender, RoutedEventArgs args) =>
        await ViewModel.Display.RefreshColorAsync(Lifetime);

    private async void BladeColorApplyClick(object sender, RoutedEventArgs args) =>
        await ViewModel.Display.ApplyColorAsync(Lifetime);

    private async void BladeColorInstallClick(object sender, RoutedEventArgs args) =>
        await ViewModel.Display.InstallColorAsync(Lifetime);

    private async void BladeColorRestoreClick(object sender, RoutedEventArgs args) =>
        await ViewModel.Display.RestoreColorAsync(Lifetime);
}
