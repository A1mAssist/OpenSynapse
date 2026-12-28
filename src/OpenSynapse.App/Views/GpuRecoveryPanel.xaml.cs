using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;
using Windows.System;
using Windows.UI.Core;

namespace OpenSynapse.App.Views;

public sealed partial class GpuRecoveryPanel : UserControl
{
    private MainWindow? _host;
    private GlobalHotkey? _draft;
    private bool _subscribed, _available, _confirming;

    internal bool HasDraft => _confirming || _host?.GpuRecoveryBusy == true || _draft != _host?.BehaviorSettings.GpuRecoveryHotkey;

    public GpuRecoveryPanel()
    {
        InitializeComponent();
        RecoveryExpander.Expanding += (_, _) =>
        {
            if (RecoveryControls is not null) return;
            FindName(nameof(RecoveryControls));
            ShortcutText.AddHandler(KeyDownEvent, new KeyEventHandler(RecordShortcut), true);
            ShortcutText.Text = _draft?.Format() ?? string.Empty;
            Subscribe();
            RefreshStatus();
        };
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) =>
        {
            if (_subscribed && _host is not null) _host.GpuRecoveryChanged -= RefreshStatus;
            _subscribed = false;
            _host?.SuspendPowerModeHotkeys(false);
        };
    }

    internal void Initialize(MainWindow host)
    {
        if (_host != host)
        {
            _host = host;
            _draft = host.BehaviorSettings.GpuRecoveryHotkey;
            if (ShortcutText is not null) ShortcutText.Text = _draft?.Format() ?? string.Empty;
        }
        Subscribe();
        RefreshStatus();
    }

    private void Subscribe()
    {
        if (RecoveryControls is null || !IsLoaded || _subscribed || _host is null) return;
        _host.GpuRecoveryChanged += RefreshStatus;
        _subscribed = true;
    }

    internal void RefreshAvailability(DedicatedGpuModeStatus status)
    {
        _available = status.BlockReason != DedicatedGpuModeBlockReason.NoDiscreteGraphics &&
            !status.DeviceState.IsDisabled();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (RecoveryControls is null) return;
        var busy = _host?.GpuRecoveryBusy == true;
        RecoverButton.IsEnabled = _available && !busy && !_confirming;
        SaveButton.IsEnabled = !busy && !_confirming;
        if (_host is not null) StatusText.Text = _host.GpuRecoveryStatus;
    }

    private void ShortcutGotFocus(object sender, RoutedEventArgs e) => _host?.SuspendPowerModeHotkeys(true);
    private void ShortcutLostFocus(object sender, RoutedEventArgs e) => _host?.SuspendPowerModeHotkeys(false);

    private void RecordShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Tab) return;
        e.Handled = true;
        if (e.Key == VirtualKey.Escape) { SaveButton.Focus(FocusState.Programmatic); return; }
        if (e.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
        static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
        var modifiers = (Down(VirtualKey.Menu) ? 1u : 0) | (Down(VirtualKey.Control) ? 2u : 0) |
            (Down(VirtualKey.Shift) ? 4u : 0) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8u : 0);
        var key = new GlobalHotkey(modifiers, (uint)e.Key);
        if (!GlobalHotkey.IsValid(key)) { StatusText.Text = AppStrings.Text("BladePowerLinkHotkeyHint"); return; }
        _draft = key;
        ShortcutText.Text = key.Format();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        _draft = null;
        ShortcutText.Text = string.Empty;
    }

    private async Task<bool> ConfirmAsync(bool shortcut)
    {
        if (_confirming) return false;
        _confirming = true;
        RefreshStatus();
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = AppStrings.Text("GpuRecoveryTitle"),
                Content = AppStrings.Text("GpuRecoveryWarning/Message") + (shortcut ?
                    "\n\n" + AppStrings.Text("GpuRecoveryShortcutHint/Text") : string.Empty),
                PrimaryButtonText = AppStrings.Text(shortcut ? "GpuRecoverySave/Content" : "GpuRecoveryRestart/Content"),
                CloseButtonText = AppStrings.Text("GpuRecoveryCancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _confirming = false; RefreshStatus(); }
    }

    private async void RecoverClick(object sender, RoutedEventArgs e)
    {
        if (_host?.GpuRecoveryBusy == true || !_available || _confirming) return;
        try
        {
            if (await ConfirmAsync(shortcut: false) && _host is not null) await _host.RecoverGpuAsync("button");
        }
        catch (Exception exception) { StatusText.Text = AppStrings.FormatText("GpuRecoveryFailed", exception.Message); }
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_host is null || _host.GpuRecoveryBusy || _confirming) return;
        SaveButton.Focus(FocusState.Programmatic);
        try
        {
            if (_draft is not null && _draft != _host.BehaviorSettings.GpuRecoveryHotkey &&
                !await ConfirmAsync(shortcut: true)) return;
            _host.SaveGpuRecoveryHotkey(_draft);
        }
        catch (Exception exception) { StatusText.Text = AppStrings.FormatText("GpuRecoveryShortcutError", exception.Message); }
    }

#if DEBUG
    internal void InitializePreview()
    {
        _available = true;
        RefreshStatus();
    }
#endif
}
