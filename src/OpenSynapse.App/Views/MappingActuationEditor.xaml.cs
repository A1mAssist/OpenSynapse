using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class MappingActuationEditor : UserControl
{
    public MappingActuationEditor() => InitializeComponent();

    private async void ApplyActuationClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidMappingViewModel mapping) await mapping.ApplyActuationAsync();
    }

    private async void ApplyAllActuationsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidMappingViewModel mapping) await mapping.ApplyActuationAsync(allKeys: true);
    }
}
