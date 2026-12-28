using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private DispatcherTimer? _gamepadCalibrationTimer;
    private bool _gamepadCalibrationTickInFlight;

    private async void GamepadSelectorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RazerGamepadDeviceRowViewModel row }) return;
        StopGamepadCalibration();
        SelectDevice("gamepad");
        await ViewModel.Accessories.SelectGamepadAsync(row, Lifetime);
        UpdateDeviceSelector("gamepad");
    }

    private async void GamepadRefreshClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.LoadAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadApplyPollingProfileClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.ApplyPollingProfileAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Realizing a cached profile combo also raises SelectionChanged. Its value was
        // already read by LoadPollingProfileCoreAsync; only user input selects another slot.
        if (sender is not ComboBox { IsLoaded: true, SelectedIndex: >= 0 } combo ||
            !combo.IsDropDownOpen && combo.FocusState == FocusState.Unfocused) return;
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.LoadPollingForSelectedProfileAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadApplyStickClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        if (sender is Button { Tag: RazerGamepadStickRowViewModel row })
        {
            await (ViewModel.Accessories.SelectedGamepad?.ApplyStickAsync(row, Lifetime) ?? Task.CompletedTask);
        }
    }

    private async void GamepadApplyTriggerClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        if (sender is Button { Tag: RazerGamepadTriggerRowViewModel row })
        {
            await (ViewModel.Accessories.SelectedGamepad?.ApplyTriggerAsync(row, Lifetime) ?? Task.CompletedTask);
        }
    }

    private async void GamepadApplyDpadClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.ApplyDpadAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadApplyVibrationClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.ApplyVibrationAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadApplyAudioHapticsClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibration();
        await (ViewModel.Accessories.SelectedGamepad?.ApplyAudioHapticsAsync(Lifetime) ?? Task.CompletedTask);
    }

    private async void GamepadStartCalibrationClick(object sender, RoutedEventArgs e)
    {
        var gamepad = ViewModel.Accessories.SelectedGamepad;
        if (gamepad is null) return;
        StopGamepadCalibrationTimer();
        await gamepad.StartCalibrationAsync(Lifetime);
        if (gamepad.IsCalibrationSampling)
        {
            StartGamepadCalibrationTimer();
        }
    }

    private void GamepadCancelCalibrationClick(object sender, RoutedEventArgs e) =>
        StopGamepadCalibration();

    private async void GamepadApplyCalibrationClick(object sender, RoutedEventArgs e)
    {
        StopGamepadCalibrationTimer();
        await (ViewModel.Accessories.SelectedGamepad?.ApplyCalibrationAsync(Lifetime) ?? Task.CompletedTask);
    }

    private void StartGamepadCalibrationTimer()
    {
        if (_gamepadCalibrationTimer is null)
        {
            _gamepadCalibrationTimer = new DispatcherTimer
            {
                // The vendor V3 calibration handler polls raw input every 10 ms.
                Interval = TimeSpan.FromMilliseconds(10),
            };
            _gamepadCalibrationTimer.Tick += GamepadCalibrationTick;
        }

        if (!_gamepadCalibrationTimer.IsEnabled)
        {
            _gamepadCalibrationTimer.Start();
        }
    }

    private async void GamepadCalibrationTick(object? sender, object e)
    {
        if (_gamepadCalibrationTickInFlight) return;
        var gamepad = ViewModel.Accessories.SelectedGamepad;
        if (gamepad is null || !gamepad.IsCalibrationSampling)
        {
            StopGamepadCalibrationTimer();
            return;
        }

        _gamepadCalibrationTickInFlight = true;
        try
        {
            await gamepad.SampleCalibrationAsync(Lifetime);
            if (!gamepad.IsCalibrationSampling)
            {
                StopGamepadCalibrationTimer();
            }
        }
        finally
        {
            _gamepadCalibrationTickInFlight = false;
        }
    }

    private void StopGamepadCalibration()
    {
        StopGamepadCalibrationTimer();
        var gamepad = ViewModel.Accessories.SelectedGamepad;
        if (gamepad?.IsCalibrationSampling == true)
        {
            gamepad.CancelCalibration();
        }
    }

    private void StopGamepadCalibrationTimer()
    {
        if (_gamepadCalibrationTimer is { IsEnabled: true })
        {
            _gamepadCalibrationTimer.Stop();
        }
    }
}
