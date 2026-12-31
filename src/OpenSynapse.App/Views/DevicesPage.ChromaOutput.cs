using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private async void RetryChromaOutputClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: RazerHidDeviceViewModel device })
            await device.RetryChromaOutputAsync(Host?.LifetimeToken ?? default);
    }
}
