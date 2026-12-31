using Microsoft.UI.Xaml;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private async void SaveKeyboardMappingPolicyClick(object sender, RoutedEventArgs e) =>
        await (((sender as FrameworkElement)?.DataContext as ViewModels.RazerHidDeviceViewModel ??
            SelectedRazerHidDevice)?.SaveKeyboardMappingPolicyAsync(Host?.LifetimeToken ?? default) ?? Task.CompletedTask);

    private async void SaveKeyboardMappingToOnboardClick(object sender, RoutedEventArgs e) =>
        await (((sender as FrameworkElement)?.DataContext as ViewModels.RazerHidDeviceViewModel ??
            SelectedRazerHidDevice)?.SaveKeyboardMappingToOnboardAsync(Host?.LifetimeToken ?? default) ?? Task.CompletedTask);
}
