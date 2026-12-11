using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private async void LightingHardwareControlToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle)
        {
            return;
        }

        var settings = Host.BehaviorSettings;
        var previous = settings.LightingHardwareControlDisabled;
        if (toggle.IsOn == previous)
        {
            return;
        }

        _behaviorUiReady = false;
        try
        {
            if (XamlRoot is null)
            {
                toggle.IsOn = previous;
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = AppStrings.Text("LightingHardwareControlRestartTitle"),
                Content = AppStrings.Text("LightingHardwareControlRestartPrompt"),
                PrimaryButtonText = AppStrings.Text("LightingHardwareControlRestartConfirm"),
                CloseButtonText = AppStrings.Text("LiteModeRestartCancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                toggle.IsOn = previous;
                return;
            }

            try
            {
                settings.LightingHardwareControlDisabled = toggle.IsOn;
                settings.Save();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or
                InvalidOperationException or System.Security.SecurityException)
            {
                settings.LightingHardwareControlDisabled = previous;
                toggle.IsOn = previous;
                ViewModel.ReportApplicationError(AppStrings.FormatText(
                    "BehaviorSettingError", exception.Message));
                return;
            }

            ShutdownLightingToggle.IsEnabled = !toggle.IsOn;
            DisplayOffLightingToggle.IsEnabled = !toggle.IsOn;
            ChromaRestCard.Visibility = toggle.IsOn || settings.LiteModeEnabled
                ? Visibility.Collapsed
                : Visibility.Visible;
            ((App)Application.Current).RequestRestart(settings.LiteModeEnabled);
        }
        finally
        {
            _behaviorUiReady = true;
        }
    }
}
