using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private async void RazerHidCheckFirmwareClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.RazerHid.SelectedDevice?.CheckFirmwareUpdateAsync(Lifetime) ?? Task.CompletedTask);

    private async void RazerHidInstallFirmwareClick(object sender, RoutedEventArgs e)
    {
        if (await ConfirmFirmwareInstallAsync() && ViewModel.RazerHid.SelectedDevice is { } device)
        {
            await device.InstallFirmwareUpdateAsync(Lifetime);
        }
    }

    private async void RazerHidOpenFirmwareSupportClick(object sender, RoutedEventArgs e) =>
        await OpenFirmwareSupportAsync(ViewModel.RazerHid.SelectedDevice?.FirmwareUpdateGuideUrl);

    private async void KeyboardCheckFirmwareClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.Accessories.SelectedKeyboard?.CheckFirmwareUpdateAsync(Lifetime) ?? Task.CompletedTask);

    private async void KeyboardInstallFirmwareClick(object sender, RoutedEventArgs e)
    {
        if (await ConfirmFirmwareInstallAsync() && ViewModel.Accessories.SelectedKeyboard is { } keyboard)
        {
            await keyboard.InstallFirmwareUpdateAsync(Lifetime);
        }
    }

    private async void KeyboardOpenFirmwareSupportClick(object sender, RoutedEventArgs e) =>
        await OpenFirmwareSupportAsync(ViewModel.Accessories.SelectedKeyboard?.FirmwareUpdateGuideUrl);

    private async Task<bool> ConfirmFirmwareInstallAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppStrings.Text("FirmwareInstallConfirmTitle"),
            Content = AppStrings.Text("FirmwareInstallConfirmBody"),
            PrimaryButtonText = AppStrings.Text("FirmwareDownloadAndRunButton"),
            CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static async Task OpenFirmwareSupportAsync(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }
}
