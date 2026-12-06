using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private bool _colorCalibrationRead;

    private async Task EnsureDisplayColorCalibrationAsync()
    {
        if (_colorCalibrationRead || Host is null || DataContext is not MainViewModel model) return;
        _colorCalibrationRead = true;
        try
        {
            await model.Display.RefreshColorCalibrationAsync(Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
    }

    private async void RefreshDisplayColorProfilesClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Display.RefreshColorCalibrationAsync(Lifetime);

    private async void ApplyDisplayColorProfileClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Display.ApplyColorProfileAsync(Lifetime);

    private async void RestoreFactoryColorProfilesClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Display.RestoreFactoryColorProfilesAsync(Lifetime);

    private async void OpenWindowsColorManagementClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Display.OpenWindowsColorManagementAsync(Lifetime);
}
