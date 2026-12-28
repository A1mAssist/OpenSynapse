using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _keyboardGamepadUiReady;
    private bool _keyboardGamepadBusy;
    private KeyboardGamepadState? _keyboardGamepadState;

    private async Task RefreshKeyboardGamepadUiAsync()
    {
        if (_keyboardGamepadBusy)
        {
            return;
        }

        var status = await Task.Run(RazerKeyboardGamepadDevice.GetStatus);
        DispatcherQueue.TryEnqueue(() => ApplyKeyboardGamepadState(
            status.Error is null
                ? new KeyboardGamepadState(status.Present, status.Disabled)
                : null));
    }

    private void ApplyKeyboardGamepadState(KeyboardGamepadState? state)
    {
        if (_keyboardGamepadBusy)
        {
            return;
        }

        _keyboardGamepadState = state;
        _keyboardGamepadUiReady = false;
        if (state is null)
        {
            KeyboardGamepadToggle.IsOn = false;
            KeyboardGamepadToggle.IsEnabled = false;
            KeyboardGamepadStatusText.Text =
                AppStrings.Text("KeyboardGamepadServiceUnavailable");
        }
        else if (!state.Value.Present)
        {
            KeyboardGamepadToggle.IsOn = false;
            KeyboardGamepadToggle.IsEnabled = false;
            KeyboardGamepadStatusText.Text = AppStrings.Text("KeyboardGamepadNotFound");
        }
        else
        {
            KeyboardGamepadToggle.IsOn = state.Value.Disabled;
            KeyboardGamepadToggle.IsEnabled = true;
            KeyboardGamepadStatusText.Text = AppStrings.Text(
                state.Value.Disabled ? "KeyboardGamepadDisabled" : "KeyboardGamepadEnabled");
        }

        _keyboardGamepadUiReady = true;
    }

    private async void KeyboardGamepadToggled(object sender, RoutedEventArgs e)
    {
        if (!_keyboardGamepadUiReady ||
            _keyboardGamepadBusy ||
            sender is not ToggleSwitch toggle)
        {
            return;
        }

        var disableController = toggle.IsOn;
        _keyboardGamepadBusy = true;
        _keyboardGamepadUiReady = false;
        toggle.IsEnabled = false;
        KeyboardGamepadStatusText.Text = AppStrings.Text("KeyboardGamepadApplying");
        try
        {
            // The toggle means "disable the virtual controller", so the service
            // receives the inverse for the device's enabled state.
            var result = await RazerKeyboardGamepadDevice
                .SetEnabledWithFallbackAsync(!disableController);
            if (result is true)
            {
                _keyboardGamepadBusy = false;
                await RefreshKeyboardGamepadUiAsync();
                return;
            }

            toggle.IsOn = !disableController;
            KeyboardGamepadStatusText.Text = result is null
                ? AppStrings.Text("KeyboardGamepadServiceUnavailable")
                : AppStrings.Text("KeyboardGamepadFailed");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            toggle.IsOn = !disableController;
            KeyboardGamepadStatusText.Text =
                AppStrings.FormatText("KeyboardGamepadError", exception.Message);
        }
        finally
        {
            _keyboardGamepadBusy = false;
            _keyboardGamepadUiReady = true;
            if (KeyboardGamepadToggle.IsEnabled == false)
            {
                KeyboardGamepadToggle.IsEnabled = true;
            }
        }
    }
}
