using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.Controls;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private PerformanceOverlayWindow? _performanceOverlayWindow;
    private bool _overlayEditorOpen;
    private PerformanceOverlaySettings? _overlayPreviewSettings;
    internal PerformanceOverlaySettings? PerformanceOverlayPreview => _overlayEditorOpen
        ? _overlayPreviewSettings ?? _behaviorSettings.GetPerformanceOverlay() : null;

    internal void RestorePerformanceOverlay()
    {
        if (_behaviorSettings.PerformanceOverlayEnabled)
        {
            SetPerformanceOverlayEnabled(true);
        }
    }

    internal void RefreshPerformanceOverlayLayout()
    {
        _performanceOverlayWindow?.RefreshLayout(_overlayPreviewSettings, _overlayEditorOpen);
        UpdatePerformanceSamplingState();
        RefreshTaskbarStatus(readBatteries: false);
    }

    internal void RefreshPerformanceOverlayTopmost() => _performanceOverlayWindow?.RefreshAlwaysOnTop();

    internal void SetPerformanceOverlayEnabled(bool enabled)
    {
        _behaviorSettings.PerformanceOverlayEnabled = enabled;
        if (!enabled)
        {
            _performanceOverlayEnabled = false;
            UpdatePerformanceSamplingState();
            ClosePerformanceOverlayWindow();
            RefreshTaskbarStatus(readBatteries: false);
            return;
        }

        if (_performanceOverlayWindow is null)
        {
            var window = new PerformanceOverlayWindow(_viewModel, _behaviorSettings);
            window.CustomizeRequested += async () => await EditPerformanceOverlayAsync();
            window.SettingsChanged += RefreshPerformanceOverlayLayout;
            window.SettingsRequested += () =>
            {
                _settingsPage?.InitializeBehaviorSettingsUi();
                RequestExternalNavigation("settings");
            };
            window.CloseRequested += () =>
            {
                _settingsPage?.InitializeBehaviorSettingsUi();
                SetPerformanceOverlayEnabled(false);
            };
            window.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_performanceOverlayWindow, window)) return;
                _performanceOverlayWindow = null;
                if (!_performanceOverlayEnabled) return;
                _performanceOverlayEnabled = false;
                _behaviorSettings.PerformanceOverlayEnabled = false;
                try
                {
                    _behaviorSettings.Save();
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or
                    InvalidOperationException or System.Security.SecurityException)
                {
                }
                UpdatePerformanceSamplingState();
                RefreshTaskbarStatus(readBatteries: false);
            };
            _performanceOverlayWindow = window;
            window.AppWindow.Show(false);
        }

        _performanceOverlayEnabled = true;
        UpdatePerformanceSamplingState();
        RefreshTaskbarStatus(readBatteries: false);
    }

    internal async Task EditPerformanceOverlayAsync()
    {
        if (_overlayEditorOpen) return;
        _overlayEditorOpen = true;
        var previous = _behaviorSettings.GetPerformanceOverlay();
        var saved = false;
        try
        {
            RestoreAndActivate();
            for (var attempt = 0; RootLayout.XamlRoot is null && attempt < 20; attempt++)
                await Task.Delay(50, _lifetime.Token);
            if (RootLayout.XamlRoot is null) return;
            var editor = new PerformanceOverlayEditor(_viewModel, previous);
            editor.OptionsChanged += options =>
            {
                _overlayPreviewSettings = options;
                RefreshPerformanceOverlayLayout();
            };
            var dialog = new ContentDialog
            {
                XamlRoot = RootLayout.XamlRoot, Title = AppStrings.Text("PerformanceOverlayCustomize"),
                Content = editor, PrimaryButtonText = AppStrings.Text("PerformanceOverlaySave"),
                CloseButtonText = AppStrings.Text("PerformanceOverlayCancel"), DefaultButton = ContentDialogButton.Primary,
            };
            dialog.Resources["ContentDialogMaxWidth"] = 660d;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (editor.Options.IsEmpty)
                {
                    args.Cancel = true;
                    editor.ShowError(AppStrings.Text("PerformanceOverlayChooseItems"));
                    return;
                }
                try
                {
                    _behaviorSettings.PerformanceOverlay = editor.Options.Normalize();
                    _behaviorSettings.Save();
                    saved = true;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                    InvalidOperationException or System.Security.SecurityException)
                {
                    _behaviorSettings.PerformanceOverlay = previous;
                    args.Cancel = true;
                    editor.ShowError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
                }
            };
            RefreshPerformanceOverlayLayout();
            await dialog.ShowAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _viewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
        finally
        {
            if (!saved) _behaviorSettings.PerformanceOverlay = previous;
            _overlayPreviewSettings = null;
            _overlayEditorOpen = false;
            RefreshPerformanceOverlayLayout();
        }
    }

    private void ClosePerformanceOverlayWindow()
    {
        var window = _performanceOverlayWindow;
        _performanceOverlayWindow = null;
        window?.Close();
    }
}
