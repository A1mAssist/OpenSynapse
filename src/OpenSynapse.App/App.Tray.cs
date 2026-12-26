using Microsoft.UI.Xaml;
using OpenSynapse.App.Runtime;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Displays;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.Windows.Sensors;
using Velopack;
using Velopack.Locators;
namespace OpenSynapse.App;

public partial class App
{
    private void OnBladePerformanceModeChangedByUser(OpenSynapse.Core.Devices.BladePerformanceMode mode)
    {
        var modeText = mode switch
        {
            OpenSynapse.Core.Devices.BladePerformanceMode.Balanced => AppStrings.Text("Text_9753B259"),
            OpenSynapse.Core.Devices.BladePerformanceMode.Gaming => AppStrings.Text("Text_GamingPerformanceMode"),
            OpenSynapse.Core.Devices.BladePerformanceMode.Performance => AppStrings.Text("Text_C1DB7AE1"),
            OpenSynapse.Core.Devices.BladePerformanceMode.Custom => AppStrings.Text("Text_598C5804"),
            OpenSynapse.Core.Devices.BladePerformanceMode.Silent => AppStrings.Text("Text_60E54E25"),
            OpenSynapse.Core.Devices.BladePerformanceMode.BatterySaver => AppStrings.Text("Text_EE43F0B1"),
            OpenSynapse.Core.Devices.BladePerformanceMode.Hyperboost => "HyperBoost",
            _ => mode.ToString(),
        };
        ShowModeNotification(
            AppStrings.Text("Text_B5DCD004"),
            AppStrings.FormatText("PerformanceModeNotification", modeText), "performance-mode");
    }

    internal void NotifyPerformanceModeRequested(OpenSynapse.Core.Devices.BladePerformanceMode mode) =>
        OnBladePerformanceModeChangedByUser(mode);

    private void OnBladeGamingModeChangedByUser(bool enabled) => ShowModeNotification(
        AppStrings.Text("Text_F5627AEF"),
        enabled
            ? AppStrings.Text("Text_4D59EFD5")
            : AppStrings.Text("Text_7D9D5842"), "gaming-mode");

    private void OnBladeGamingModeStateChanged(bool enabled) =>
        BladeGameModeRuntime.Apply(_bladeFnRuntime, enabled, _diagnosticLog);

    private void OnBladeTouchpadChangedByUser(bool enabled) => ShowModeNotification(
        AppStrings.Text("Text_0A982CB6"),
        enabled ? AppStrings.Text("Text_B56E2FE0") : AppStrings.Text("Text_F21C10DE"), "touchpad");

    private void OnBladeOneTimeFullChargeChangedByUser(bool enabled) => ShowModeNotification(
        AppStrings.Text("Text_5BE3EA9C"),
        enabled ? AppStrings.Text("Text_0B549ED2") : AppStrings.Text("Text_E0468C2D"), "one-time-charge");

    private void OnInternalDisplayRefreshRateChangedByUser(int hertz) => ShowModeNotification(
        AppStrings.Text("Text_8A7CE3A6"),
        AppStrings.FormatText("RefreshRateNotification", hertz), "refresh-rate");

    private void OnProfileSwitchNotificationRequested(string title, string body) =>
        ShowModeNotification(title, body, "profile-switch");

    private void OnMacroContinuousPlaybackStarted(string title, string body)
    {
        if (_behaviorSettings.MacroPlaybackNotificationsEnabled)
        {
            ShowNotification(title, body, "macro-playback");
        }
    }

    private void ShowModeNotification(string title, string body, string tag)
    {
        if (_behaviorSettings.ModeChangeNotificationsEnabled)
        {
            ShowNotification(title, body, tag);
        }
    }

    private bool ShowNotification(string title, string body, string tag)
    {
        if (Volatile.Read(ref _closing) != 0) return false;
        var dispatcher = _window?.DispatcherQueue ?? _notificationOsd?.DispatcherQueue;
        if (dispatcher is null) return false;
        if (!dispatcher.HasThreadAccess)
            return dispatcher.TryEnqueue(() => ShowNotification(title, body, tag));

        try
        {
            _notificationOsd ??= new NotificationOsdWindow();
            _notificationOsd.ApplySettings(_behaviorSettings);
            _notificationOsd.ShowNotification(title, body, tag);
            return true;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("notifications", $"show failed: {exception}");
            return false;
        }
    }

    internal void RefreshNotificationOsdSettings() =>
        _notificationOsd?.ApplySettings(_behaviorSettings);

    /// <summary>
    /// Creates the hidden OSD window after startup so the first shortcut does not
    /// pay for XAML activation and window creation on the input path.
    /// </summary>
    internal void PrewarmNotificationOsd()
    {
        if (Volatile.Read(ref _closing) != 0) return;
        var dispatcher = _window?.DispatcherQueue ?? _notificationOsd?.DispatcherQueue;
        if (dispatcher is null) return;
        if (!dispatcher.HasThreadAccess)
        {
            _ = dispatcher.TryEnqueue(PrewarmNotificationOsd);
            return;
        }

        try
        {
            _notificationOsd ??= new NotificationOsdWindow();
            _notificationOsd.ApplySettings(_behaviorSettings);
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("notifications", $"OSD prewarm failed: {exception}");
        }
    }

    internal void PreviewNotificationOsd() => ShowNotification(
        AppStrings.Text("NotificationOsdPreviewTitle"),
        AppStrings.Text("NotificationOsdPreviewBody"), "osd-preview");

    private void CloseNotificationOsd()
    {
        if (_notificationOsd is not { } osd) return;
        try
        {
            if (!osd.DispatcherQueue.HasThreadAccess)
            {
                _ = osd.DispatcherQueue.TryEnqueue(CloseNotificationOsd);
                return;
            }
            _notificationOsd = null;
            osd.Close();
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("notifications", $"OSD close failed: {exception.Message}");
        }
    }

    private void InitializeTray(MainWindow window, MainViewModel viewModel)
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
        _trayMenuWindow?.CloseMenuHost();
        _trayMenuWindow = null;
        try
        {
            var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenSynapse.ico");
            _trayIcon = new WindowsTrayIcon(
                windowHandle,
                "OpenSynapse",
                iconPath,
                message => _diagnosticLog.TryWrite("tray", message));
            _trayMenuWindow = new TrayMenuWindow();
            _trayIcon.ShowRequested += window.RequestActivation;
            _trayIcon.MenuRequested += _trayMenuWindow.ShowAt;
            _trayMenuWindow.BatterySnapshot = () => _behaviorSettings.TrayBatteryLevelsEnabled
                ? viewModel.Tray.ConnectedBatteries
                : Array.Empty<PeripheralBattery>();
            _trayMenuWindow.BatteryReader = viewModel.Tray.ReadBatteriesAsync;
            _trayMenuWindow.PerformanceSnapshot = () =>
                viewModel.Blade.CanWritePerformanceMode && viewModel.Blade.PerformanceModes.Count > 0
                    ? viewModel.Blade.PerformanceModeCards
                        .Where(card => viewModel.Blade.CanApplyPerformanceModeFromTray(card.Mode))
                        .Select(static card => new TrayPerformanceMode(
                            card.Index, card.Name, card.IconGlyph, card.IsSelected))
                        .ToArray()
                    : Array.Empty<TrayPerformanceMode>();
            _trayMenuWindow.PerformanceApplier = async (index, cancellationToken) =>
            {
                var blade = viewModel.Blade;
                if (!blade.CanWritePerformanceMode ||
                    index < 0 || index >= blade.PerformanceModes.Count)
                {
                    return false;
                }

                blade.PerformanceModeIndex = index;
                await blade.ApplyPerformanceModeAsync(cancellationToken);
                return blade.PerformanceModeIndex == index;
            };
            _trayMenuWindow.ShowRequested += window.RequestActivation;
            _trayMenuWindow.NavigationRequested += window.RequestNavigation;
            _trayMenuWindow.DeviceRequested += window.RequestDeviceNavigation;
            _trayMenuWindow.ExitRequested += window.RequestExit;
            _trayIcon.Unavailable += () =>
            {
                // Explorer can refuse tray additions for a while after a shell
                // restart. Keep the background lifecycle instead of popping the
                // window and turning the tray icon off for good.
                _diagnosticLog.TryWrite(
                    "tray",
                    "tray icon is temporarily unavailable; keeping background lifecycle and waiting for the next Explorer notification");
            };
            window.EnableTrayLifecycle();
        }
        catch (Exception exception)
        {
            _trayIcon?.Dispose();
            _trayIcon = null;
            _trayMenuWindow?.CloseMenuHost();
            _trayMenuWindow = null;
            viewModel.ReportApplicationError(AppStrings.FormatText("TrayInitializationError", exception.Message));
        }
    }

    internal void RefreshTrayLocalization() => _trayMenuWindow?.RefreshLocalization();

    private void SetTaskbarStatusEnabled(bool enabled) =>
        _taskbarStatusPresenter?.SetEnabled(enabled);

    private void RefreshTaskbarStatus(bool readBatteries) =>
        _taskbarStatusPresenter?.RefreshNow(readBatteries, _window?.PerformanceOverlayPreview);
}
