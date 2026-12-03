using Microsoft.UI.Xaml;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private WindowsGlobalHotkeys? _gpuRecoveryHotkey;
    private bool _gpuRecoveryInitialized, _gpuRecoveryBusy;
    private long _gpuRecoveryNextAttempt;
    private string _gpuRecoveryStatus = string.Empty;
    internal bool GpuRecoveryBusy => _gpuRecoveryBusy;
    internal string GpuRecoveryStatus => _gpuRecoveryStatus;
    internal event Action? GpuRecoveryChanged;

    private void InitializeGpuRecovery()
    {
        _gpuRecoveryInitialized = true;
        RefreshGpuRecoveryHotkey();
    }

    private void ReplaceGpuRecoveryHotkey(GlobalHotkey? key)
    {
        if (key is not null && _viewModel.Blade.CanManageGpuMode)
        {
            if (_gpuRecoveryHotkey is null)
            {
                _gpuRecoveryHotkey = new(WinRT.Interop.WindowNative.GetWindowHandle(this), 0x5390);
                _gpuRecoveryHotkey.Pressed += key => { _ = RecoverGpuAsync("hotkey"); };
            }
            _gpuRecoveryHotkey.Replace([key]);
        }
        else _gpuRecoveryHotkey?.Replace([]);
    }

    private void RefreshGpuRecoveryHotkey()
    {
        if (!_gpuRecoveryInitialized) return;
        try
        {
            ReplaceGpuRecoveryHotkey(_powerModeSuspended && _powerModeWindowActive
                ? null : _behaviorSettings.GpuRecoveryHotkey);
        }
        catch (Exception exception)
        {
            var message = AppStrings.FormatText("GpuRecoveryShortcutError", exception.Message);
            if (_gpuRecoveryStatus != message) _diagnosticLog.TryWrite("gpu-recovery", message);
            SetGpuRecoveryStatus(message);
        }
    }

    internal void SaveGpuRecoveryHotkey(GlobalHotkey? key)
    {
        if (key is not null && (!GlobalHotkey.IsValid(key) ||
            _behaviorSettings.BladePowerModes.Hotkeys.Any(other =>
                other.Modifiers == key.Modifiers && other.VirtualKey == key.VirtualKey)))
            throw new InvalidOperationException(AppStrings.Text("GpuRecoveryShortcutConflict"));
        var previous = _behaviorSettings.GpuRecoveryHotkey;
        try
        {
            ReplaceGpuRecoveryHotkey(key);
            _behaviorSettings.GpuRecoveryHotkey = key;
            _behaviorSettings.Save();
        }
        catch
        {
            _behaviorSettings.GpuRecoveryHotkey = previous;
            RefreshGpuRecoveryHotkey();
            throw;
        }
        RefreshGpuRecoveryHotkey();
        SetGpuRecoveryStatus(AppStrings.Text(key is null ? "GpuRecoveryShortcutDisabled" : "GpuRecoveryShortcutSaved"));
    }

    internal async Task RecoverGpuAsync(string source)
    {
        if (!_gpuRecoveryInitialized || _gpuRecoveryBusy) return;
        if (Environment.TickCount64 < _gpuRecoveryNextAttempt)
        {
            SetGpuRecoveryStatus(AppStrings.Text("GpuRecoveryCooldown"), notify: true);
            return;
        }
        if (!_viewModel.Blade.CanManageGpuMode)
        {
            SetGpuRecoveryStatus(AppStrings.Text("GpuRecoveryUnavailable"), notify: true);
            return;
        }
        _gpuRecoveryBusy = true;
        _gpuRecoveryNextAttempt = Environment.TickCount64 + 30_000;
        SetGpuRecoveryStatus(AppStrings.Text("GpuRecoveryRunning"), notify: true);
        _diagnosticLog.TryWrite("gpu-recovery", $"requested: source={source}, blade=0x{_viewModel.Blade.BladeProductId:X4}");
        try
        {
            var result = await _viewModel.Blade.RecoverDedicatedGpuAsync(_lifetime.Token);
            _diagnosticLog.TryWrite("gpu-recovery", $"completed: outcome={result.Outcome}, code={result.ErrorCode}");
            if (!_gpuRecoveryInitialized) return;
            var message = result.ErrorCode switch
            {
                DedicatedGpuOperationUncertainException.PendingError => AppStrings.Text("GpuRecoveryUncertain"),
                170 => AppStrings.Text("GpuRecoveryBusy"),
                _ => result.Outcome switch
                {
                    BladeGpuModeApplyOutcome.Success => AppStrings.Text("GpuRecoveryCompleted"),
                    BladeGpuModeApplyOutcome.RestartRequired => AppStrings.Text("GpuRecoveryRestartRequired"),
                    BladeGpuModeApplyOutcome.Cancelled => AppStrings.Text("GpuRecoveryCancelled"),
                    BladeGpuModeApplyOutcome.NoDevice or BladeGpuModeApplyOutcome.Blocked => AppStrings.Text("GpuRecoveryUnavailable"),
                    _ => AppStrings.FormatText("GpuRecoveryFailed", result.ErrorCode),
                },
            };
            SetGpuRecoveryStatus(message, notify: true);
            _viewModel.Refresh.RequestDeviceRefresh("gpu-recovery");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("gpu-recovery", $"failed: {exception}");
            SetGpuRecoveryStatus(AppStrings.FormatText("GpuRecoveryFailed", exception.Message), notify: true);
        }
        finally
        {
            _gpuRecoveryBusy = false;
            if (_gpuRecoveryInitialized) GpuRecoveryChanged?.Invoke();
        }
    }

    private void SetGpuRecoveryStatus(string status, bool notify = false)
    {
        if (!_gpuRecoveryInitialized) return;
        _gpuRecoveryStatus = status;
        GpuRecoveryChanged?.Invoke();
        if (notify && Application.Current is App app) app.NotifyGpuRecovery(status);
    }

    private void StopGpuRecovery()
    {
        _gpuRecoveryInitialized = false;
        _gpuRecoveryHotkey?.Dispose();
        _gpuRecoveryHotkey = null;
    }
}
