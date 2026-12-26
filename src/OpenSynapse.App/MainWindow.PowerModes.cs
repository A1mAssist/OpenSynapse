using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private readonly BladePowerModeLink _powerModeLink = new();
    private DispatcherQueueTimer? _powerModeTimer;
    private WindowsGlobalHotkeys? _powerModeHotkeys;
    private BladeModeHotkey? _pendingPowerModeHotkey;
    private bool _powerModeRunning, _powerModeAgain, _powerModePreferBlade, _powerModeReversing, _powerModeSuspended, _powerModeStopped;
    private bool _powerModeWindowActive;
    private string _powerModeStatus = string.Empty;
    internal string PowerModeStatus => _powerModeStatus;
    internal event Action? PowerModeStatusChanged;

    private void InitializeBladePowerModes()
    {
        _powerModeTimer = _dispatcherQueue.CreateTimer();
        // shortcut: external changes are polled at 1 Hz; use notifications if subsecond response is needed.
        _powerModeTimer.Interval = TimeSpan.FromSeconds(1);
        _powerModeTimer.Tick += (_, _) => QueuePowerModeSync();
        _powerModeWindowActive = GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this);
        Activated += PowerModeWindowActivated;
        _viewModel.Blade.PerformanceModeChangedByUser += BladePowerModeApplied;
        RefreshBladePowerModes();
    }

    internal void RefreshBladePowerModes()
    {
        if (_powerModeTimer is null || _powerModeStopped) return;
        try { ReplacePowerModeHotkeys(_behaviorSettings.BladePowerModes); }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception)) { ReportPowerModeError(exception); }
        var settings = _behaviorSettings.BladePowerModes;
        if (_viewModel.Blade.CanWritePerformanceMode && (settings.Enabled || settings.Hotkeys.Count > 0))
        {
            if (!_powerModeTimer.IsRunning) _powerModeTimer.Start();
        }
        else
        {
            _powerModeTimer.Stop();
            _pendingPowerModeHotkey = null;
            _powerModeLink.Reset();
        }
        RefreshGpuRecoveryHotkey();
    }

    internal void SuspendPowerModeHotkeys(bool suspended)
    {
        _powerModeSuspended = suspended;
        RefreshBladePowerModes();
    }

    private void PowerModeWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _powerModeWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_powerModeSuspended) RefreshBladePowerModes();
    }

    private void ReplacePowerModeHotkeys(BladePowerModeSettings settings)
    {
        var keys = !(_powerModeSuspended && _powerModeWindowActive) && _viewModel.Blade.CanWritePerformanceMode
            ? settings.Hotkeys.Where(key => key.Mode is null || _viewModel.Blade.PerformanceModes.Contains(key.Mode.Value)).ToArray()
            : [];
        if (_powerModeHotkeys is null && keys.Length > 0)
        {
            _powerModeHotkeys = new(WinRT.Interop.WindowNative.GetWindowHandle(this));
            _powerModeHotkeys.Pressed += key =>
            {
                var hotkey = (BladeModeHotkey)key;
                _pendingPowerModeHotkey = hotkey;
                if (Application.Current is App app && _viewModel.Blade.CanWritePerformanceMode)
                {
                    var target = hotkey.Mode ?? BladeShortcutFeedback.NextPerformanceMode(_viewModel);
                    if (target is { } mode && (hotkey.Mode is null || _viewModel.Blade.CanApplyPerformanceModeFromTray(mode)))
                    {
                        app.NotifyPerformanceModeRequested(mode);
                    }
                }
                QueuePowerModeSync();
            };
        }
        _powerModeHotkeys?.Replace(keys);
    }

    internal void SaveBladePowerModes(BladePowerModeSettings settings)
    {
        settings.Validate();
        var previous = _behaviorSettings.BladePowerModes;
        ReplacePowerModeHotkeys(settings);
        try
        {
            _behaviorSettings.BladePowerModes = settings;
            _behaviorSettings.Save();
        }
        catch
        {
            _behaviorSettings.BladePowerModes = previous;
            ReplacePowerModeHotkeys(previous);
            throw;
        }
        _powerModeLink.Reset();
        SetPowerModeStatus(AppStrings.Text(settings.Enabled ? "BladePowerLinkSaved" : "BladePowerLinkDisabled"));
        RefreshBladePowerModes();
        QueuePowerModeSync();
    }

    private void BladePowerModeApplied(BladePerformanceMode mode)
    {
        if (_powerModeReversing) return;
        _powerModePreferBlade = true;
        QueuePowerModeSync();
    }

    private async void QueuePowerModeSync()
    {
        if (_powerModeStopped) return;
        _powerModeAgain = true;
        if (_powerModeRunning || _viewModel.IsBusy) return;
        _powerModeRunning = true;
        try
        {
            do
            {
                _powerModeAgain = false;
                if (!_viewModel.Blade.CanWritePerformanceMode || _viewModel.Blade.ConfirmedPerformanceMode is null)
                {
                    _pendingPowerModeHotkey = null;
                    _powerModeLink.Reset();
                    return;
                }
                if (_pendingPowerModeHotkey is { } key)
                {
                    _pendingPowerModeHotkey = null;
                    if (key.Mode is { } target)
                    {
                        if (!await _viewModel.Blade.ApplyActivePerformanceModeAsync(target, _lifetime.Token))
                            throw new InvalidOperationException(AppStrings.Text("BladePowerLinkBladeFailed"));
                    }
                    else await _viewModel.Blade.CyclePerformanceModeAsync(_lifetime.Token);
                }
                var settings = _behaviorSettings.BladePowerModes;
                if (!settings.Enabled) { _powerModeLink.Reset(); continue; }
                var snapshot = await Task.Run(WindowsPowerModes.Read, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(settings, _behaviorSettings.BladePowerModes)) continue;
                if (_viewModel.IsBusy) { _powerModeAgain = true; return; }
                if (!_viewModel.Blade.CanWritePerformanceMode || _viewModel.Blade.ConfirmedPerformanceMode is not { } current)
                { _powerModeLink.Reset(); continue; }
                if (settings.Reverse.Values.Any(mode => !_viewModel.Blade.PerformanceModes.Contains(mode)))
                    throw new InvalidOperationException(AppStrings.Text("BladePowerLinkChooseReverse"));
                var preferBlade = _powerModePreferBlade;
                _powerModePreferBlade = false;
                var change = _powerModeLink.Observe(current, snapshot.Selected, snapshot.OnAc, settings,
                    _viewModel.Blade.PerformanceModes, preferBlade);
                if (change.Windows is { } windows)
                {
                    var actual = await Task.Run(() => WindowsPowerModes.Set(windows, snapshot.OnAc), _lifetime.Token);
                    _powerModeLink.AcceptWindows(actual.Selected);
                    SetPowerModeStatus(AppStrings.Text(actual.Effective is { } effective && effective != actual.Selected
                        ? "BladePowerLinkLimited" : "BladePowerLinkSynced"));
                }
                else if (change.Blade is { } blade)
                {
                    _powerModeReversing = true;
                    try
                    {
                        if (!await _viewModel.Blade.ApplyActivePerformanceModeAsync(blade, _lifetime.Token))
                            throw new InvalidOperationException(AppStrings.Text("BladePowerLinkBladeFailed"));
                        _powerModeLink.AcceptBlade(blade);
                        SetPowerModeStatus(AppStrings.Text("BladePowerLinkSynced"));
                    }
                    finally
                    {
                        if (_viewModel.Blade.ConfirmedPerformanceMode is { } actual) _powerModeLink.AcceptBlade(actual);
                        _powerModeReversing = false;
                    }
                }
                else if (_powerModeStatus == AppStrings.Text("BladePowerLinkLimited") && snapshot.Effective == snapshot.Selected)
                    SetPowerModeStatus(AppStrings.Text("BladePowerLinkSynced"));
            } while (_powerModeAgain && !_powerModeStopped && !_viewModel.IsBusy);
        }
        catch (OperationCanceledException) when (_powerModeStopped || _lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception)) { ReportPowerModeError(exception); }
        finally { _powerModeRunning = false; }
    }

    private void SetPowerModeStatus(string status)
    {
        if (_powerModeStopped || _powerModeStatus == status) return;
        _powerModeStatus = status;
        PowerModeStatusChanged?.Invoke();
    }

    private void ReportPowerModeError(Exception exception)
    {
        var message = AppStrings.FormatText("BladePowerLinkError", exception.Message);
        if (_powerModeStopped || _powerModeStatus == message) return;
        SetPowerModeStatus(message);
        _diagnosticLog.TryWrite("blade-power-mode", message);
        _viewModel.ReportApplicationError(message);
    }

    private void StopBladePowerModes()
    {
        _powerModeStopped = true;
        _powerModeTimer?.Stop();
        Activated -= PowerModeWindowActivated;
        _viewModel.Blade.PerformanceModeChangedByUser -= BladePowerModeApplied;
        _powerModeHotkeys?.Dispose();
        _powerModeHotkeys = null;
    }
}
