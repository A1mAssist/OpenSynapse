using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.Views.DevicePanels;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _iotSettingsOpen;

    private async void IotSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_iotSettingsOpen || XamlRoot is null) return;
        _iotSettingsOpen = true;
        try
        {
            await ViewModel.Accessories.RazerIot.ScanAsync(Lifetime);
            Lifetime.ThrowIfCancellationRequested();
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Content = new ScrollViewer
                {
                    Content = new RazerIotPanel { DataContext = ViewModel.Accessories.RazerIot },
                    HorizontalScrollMode = ScrollMode.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MinWidth = 520,
                    MaxHeight = 520,
                },
                CloseButtonText = AppStrings.Text("LightingStudioDone"),
                DefaultButton = ContentDialogButton.Close,
            };
            dialog.Resources["ContentDialogMaxWidth"] = 720d;
            await dialog.ShowAsync();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        finally { _iotSettingsOpen = false; }
    }
}
