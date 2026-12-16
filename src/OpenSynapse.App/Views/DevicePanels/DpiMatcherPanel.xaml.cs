using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class DpiMatcherPanel : UserControl
{
    public DpiMatcherPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as RazerHidDeviceViewModel)?.RefreshDpiMatcherSources();
        DataContextChanged += (_, _) => (DataContext as RazerHidDeviceViewModel)?.RefreshDpiMatcherSources();
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
        {
            await model.StartDpiMatcherAsync();
        }
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        (DataContext as RazerHidDeviceViewModel)?.StopDpiMatcher();
    }

    private async void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
        {
            await model.ConfirmDpiMatcherAsync();
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        (DataContext as RazerHidDeviceViewModel)?.CancelDpiMatcher();
    }
}
