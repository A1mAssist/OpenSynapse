using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class HapticBrowserModePanel : UserControl
{
    public HapticBrowserModePanel() => InitializeComponent();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
        {
            await model.ApplyHapticBrowserSettingsAsync();
        }
    }

    private async void AddCurrentClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
        {
            await model.AddPreviousHapticBrowserApplicationAsync();
        }
    }

    private async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model &&
            sender is FrameworkElement { Tag: string path })
        {
            await model.RemoveHapticBrowserApplicationAsync(path);
        }
    }
}
