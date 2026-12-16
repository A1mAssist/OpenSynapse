using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class OledSettingsPanel : UserControl
{
    public OledSettingsPanel()
    {
        InitializeComponent();
    }

    private RazerControlPodAccessoryViewModel? Model =>
        DataContext as RazerControlPodAccessoryViewModel;

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (Model is { } model)
        {
            await model.RefreshAsync(CancellationToken.None);
        }
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (Model is { } model)
        {
            await model.ApplyAsync(CancellationToken.None);
        }
    }

    private async void PublishSystemInfoClick(object sender, RoutedEventArgs e)
    {
        if (Model is { } model)
        {
            await model.PublishSystemInformationAsync(CancellationToken.None);
        }
    }
}
