using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private void BladePerformanceCompatibilityToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.BladePerformanceCompatibilityEnabled;
        if (ViewModel.Blade.PerformanceCompatibilityVisibility != Visibility.Visible)
        {
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            return;
        }
        try
        {
            settings.BladePerformanceCompatibilityEnabled = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.BladePerformanceCompatibilityEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void InitializeTrayMenuUi()
    {
        TrayBatteryToggle.IsOn = Host.BehaviorSettings.TrayBatteryLevelsEnabled;
        TrayPerformanceToggle.IsOn = Host.BehaviorSettings.TrayPerformanceModesEnabled;
    }

    private void TrayMenuToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady) return;
        var settings = Host.BehaviorSettings;
        var battery = settings.TrayBatteryLevelsEnabled;
        var performance = settings.TrayPerformanceModesEnabled;
        try
        {
            settings.TrayBatteryLevelsEnabled = TrayBatteryToggle.IsOn;
            settings.TrayPerformanceModesEnabled = TrayPerformanceToggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.TrayBatteryLevelsEnabled = battery;
            settings.TrayPerformanceModesEnabled = performance;
            _behaviorUiReady = false;
            InitializeTrayMenuUi();
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void PerformanceOverlayToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.PerformanceOverlayEnabled;
        try
        {
            settings.PerformanceOverlayEnabled = toggle.IsOn;
            settings.Save();
            Host.SetPerformanceOverlayEnabled(toggle.IsOn);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.PerformanceOverlayEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private async void CustomizePerformanceOverlayClick(object sender, RoutedEventArgs e) =>
        await Host.EditPerformanceOverlayAsync();

    private void PerformanceOverlayTopmostToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.PerformanceOverlayAlwaysOnTop;
        try
        {
            settings.PerformanceOverlayAlwaysOnTop = toggle.IsOn;
            settings.Save();
            Host.RefreshPerformanceOverlayTopmost();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.PerformanceOverlayAlwaysOnTop = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void TaskbarStatusToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.TaskbarStatusEnabled;
        try
        {
            settings.TaskbarStatusEnabled = toggle.IsOn;
            settings.Save();
            Host.SetTaskbarStatusEnabled(toggle.IsOn);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.TaskbarStatusEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
        RefreshTaskbarBatteryChoices();
        TaskbarStatusClickToggle.IsEnabled = settings.TaskbarStatusEnabled;
    }

    private void TaskbarStatusClickToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.TaskbarStatusClickOpensApp;
        try
        {
            settings.TaskbarStatusClickOpensApp = toggle.IsOn;
            settings.Save();
            Host.RefreshTaskbarStatus();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.TaskbarStatusClickOpensApp = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void ShutdownLightingToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.TurnOffPeripheralLightingOnShutdown;
        try
        {
            settings.TurnOffPeripheralLightingOnShutdown = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.TurnOffPeripheralLightingOnShutdown = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void DisplayOffLightingToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.TurnOffPeripheralLightingOnDisplayOff;
        try
        {
            settings.TurnOffPeripheralLightingOnDisplayOff = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
                InvalidOperationException or System.Security.SecurityException)
        {
            settings.TurnOffPeripheralLightingOnDisplayOff = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }
}
