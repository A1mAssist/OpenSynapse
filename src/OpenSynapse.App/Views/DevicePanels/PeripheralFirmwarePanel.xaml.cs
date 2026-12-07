using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class PeripheralFirmwarePanel : UserControl
{
    private PeripheralFirmwareViewModel? _model;
    public PeripheralFirmwarePanel() => InitializeComponent();

    private async void PanelDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        var previous = _model;
        _model = DataContext as PeripheralFirmwareViewModel;
        if (!ReferenceEquals(previous, _model)) previous?.CancelDownload();
        Visibility = _model is null ? Visibility.Collapsed : Visibility.Visible;
        if (IsLoaded && _model is { } model) await model.EnsureCheckedAsync();
    }
    private async void PanelLoaded(object sender, RoutedEventArgs args)
    { if (_model is { } model) await model.EnsureCheckedAsync(); }
    private void PanelUnloaded(object sender, RoutedEventArgs args) => _model?.CancelDownload();
    private async void CheckClick(object sender, RoutedEventArgs args)
    { if (_model is { } model) await model.CheckAsync(); }
    private void CancelClick(object sender, RoutedEventArgs args) => _model?.CancelDownload();

    private async void DownloadClick(object sender, RoutedEventArgs args)
    {
        if (_model is not { CanDownload: true } model) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppStrings.Text("FirmwareInstallConfirmTitle"),
            Content = AppStrings.FormatText("PeripheralFirmwareConfirmTarget", model.DeviceName, model.TargetVersionText)
                + "\n\n" + AppStrings.Text("FirmwareInstallConfirmBody"),
            PrimaryButtonText = AppStrings.Text("FirmwareDownloadAndRunButton"),
            CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(_model, model))
            await model.DownloadAndStartAsync();
    }

    private async void DetectClick(object sender, RoutedEventArgs args)
    {
        if (_model is not { CanDetect: true } model) return;
        if (model.IsMaintained)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = AppStrings.Text("PeripheralFirmwareEndTitle"),
                Content = AppStrings.Text("PeripheralFirmwareEndBody"),
                PrimaryButtonText = AppStrings.Text("PeripheralFirmwareEndConfirm"),
                CloseButtonText = AppStrings.Text("Text_949856B3"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !ReferenceEquals(_model, model)) return;
        }
        await model.EndMaintenanceAndDetectAsync();
    }
}
