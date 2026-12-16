using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class SmartDimmingPanel : UserControl
{
    public SmartDimmingPanel() => InitializeComponent();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
        {
            await model.ApplySmartDimmingAsync();
        }
    }
}
