using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class MouseLightingPowerPanel : UserControl
{
    public MouseLightingPowerPanel() => InitializeComponent();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel model)
            await model.ApplyLightingPowerAsync();
    }
}
