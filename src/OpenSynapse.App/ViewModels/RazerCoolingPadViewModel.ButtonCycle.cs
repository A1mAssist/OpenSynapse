using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Microsoft.UI.Dispatching;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int SmartTargetToleranceRpm = 150;
    private int? _settledButtonTargetRpm;
    private long _lastFanPress;
    private bool _physicalGearSelected;
    private readonly DispatcherQueue? _cycleDispatcher = DispatcherQueue.GetForCurrentThread();

    private void OnCoolingPadCycleHint(string physicalDeviceKey) =>
        DispatchButton(physicalDeviceKey, HandleNativeButtonCycleAsync);

    private void DispatchButton(string physicalDeviceKey, Func<Task> action)
    {
        var service = _activeButtons;
        var reader = _buttonReader;
        if (service is null || !HandlesButtons(service) || _cycleDispatcher is not { } dispatcher ||
            !StringComparer.OrdinalIgnoreCase.Equals(service.PhysicalDeviceKey, physicalDeviceKey)) return;
        void Handle()
        {
            if (reader == _buttonReader && HandlesButtons(service)) _ = action();
        }
        if (dispatcher.HasThreadAccess) Handle();
        else dispatcher.TryEnqueue(Handle);
    }

    /// <summary>
    /// DriverMode stops firmware from acting on the physical buttons and sends
    /// report 05 instead. The verified fan-cycle report therefore has to drive
    /// the next gear directly, without waiting for a 0D:81 change that will
    /// never arrive.
    /// </summary>
    private async Task HandleNativeButtonCycleAsync()
    {
        if (_disposed || !IsConnected || IsBusy || FanLocked ||
            _fanAutoApplyCts is not null || _service is not { } service || !HandlesButtons(service) ||
            !_hasFirmwareMode || _performanceMonitor is null) return;
        var now = Environment.TickCount64;
        if (_lastFanPress != 0 && now - _lastFanPress < 200) return;
        _lastFanPress = now;
        var token = _curveCancellation?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested) return;
        var context = EditContext;
        var reader = _buttonReader;
        bool Current() => HandlesButtons(service) && _buttonReader == reader && !FanLocked &&
            !token.IsCancellationRequested && Equals(context, EditContext);
        IsBusy = true;
        RazerCoolingPadService.FanState previous = default;
        var rollback = false;
        try
        {
            await _curveTask;
            if (!Current()) return;
            var current = _curveActive ? (int)_activeCurveMode + 3 : SelectedFixedModeIndex;
            var next = (current + 1) % 6;
            var source = _curveActive ? _activeCurveSource : (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex;
            int? target = null;
            if (next >= 3)
            {
                var sample = _performanceMonitor.SampleTemperaturesAsync(
                    source != RazerCoolingPadTemperatureSource.Gpu, source != RazerCoolingPadTemperatureSource.Cpu, token).AsTask();
                var snapshot = service.ReadFanStateAsync(token);
                await Task.WhenAll(sample, snapshot);
                if (!Current()) return;
                previous = await snapshot;
                var (cpu, gpu) = await sample;
                target = RazerCoolingPadCurve.TargetRpm((RazerCoolingPadCurveMode)(next - 3), source, cpu, gpu);
                if (target is null)
                {
                    SetError(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                    return;
                }
            }
            else previous = await service.ReadFanStateAsync(token);

            if (!Current() || !previous.CanRestore) return;
            if (next < 3)
            {
                var mode = (RazerCoolingPadFixedMode)next;
                await service.SetFixedModeFromButtonCycleAsync(mode, _savedGearRpms[next], previous, token);
                rollback = true;
                if (!Current()) return;
                StopHostCurve();
                SetError(string.Empty);
                ShowFixedMode((byte)mode, _savedGearRpms[next]);
                await RefreshTargetAfterModeChangeAsync(service, token, mode);
            }
            else
            {
                await service.SetSmartModeAsync((RazerCoolingPadSmartMode)next, previous, token);
                rollback = true;
                if (!Current()) return;
                var accepted = await service.SetCurveSpeedAsync(target!.Value, token);
                if (!Current()) return;
                SelectedCurveModeIndex = next - 2;
                SelectedCurveSourceIndex = (int)source;
                ActivateSmartCurve(next - 2, source);
                ConfirmSmartTarget(accepted);
            }
            _physicalGearSelected = true;
            rollback = false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsExpected(error))
        {
            if (Current()) SetError(error.Message);
        }
        finally
        {
            if (rollback && !FanLocked && service == _service && !_disposed)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var restored = await RestoreCoolingModeAsync(previous.Mode, cleanup.Token, previous.Target);
                if (!restored && Current()) SetError(AppStrings.Text("RazerHidSettingProfileSaveRollbackFailed"));
            }
            IsBusy = false;
        }
    }

    private void ResetButtonCycle()
    {
        _awaitingFixedTargetRpm = _settledButtonTargetRpm = null;
        ResetFixedTargetObservation();
    }

    // Owner records don't follow physical presses. Never interpret an arbitrary
    // Fan1 change, a host ramp or a duplicated preset speed as a button press.
    private async Task PollPhysicalButtonAsync(CancellationToken token)
    {
        if (!_hasFixedMode || _service is not { } service || _fanAutoApplyCts is not null || FanLocked ||
            !_curveActive && SelectedFanControlIndex == 1 && SelectedCurveModeIndex == 4) return;
        var context = EditContext;
        int rpm;
        try
        {
            rpm = await service.ReadTargetRpmAsync(token);
        }
        catch (Exception error) when (IsExpected(error))
        {
            ResetFixedTargetObservation();
            return;
        }

        token.ThrowIfCancellationRequested();
        if (_disposed || IsBusy || FanLocked || _fanAutoApplyCts is not null || !Equals(context, EditContext)) return;
        if (!_curveActive) UpdateDeviceTarget(rpm, clearFixedModeStatus: _confirmedRpm != rpm);
        if (_awaitingFixedTargetRpm is { } expected)
        {
            if (rpm == expected)
            {
                ResetButtonCycle();
                ShowFixedMode((byte)SelectedFixedModeIndex, rpm);
                return;
            }
            if (Environment.TickCount64 - _awaitingFixedTargetAt < FixedTargetAwaitTimeoutMs) return;
            ResetButtonCycle();
        }

        // A ramp can cross another preset. With an active reader only a report
        // can change gears; in Normal mode mirror the firmware without writing.
        if (HandlesButtons(service) || _buttonsPaused) return;
        if (_curveActive)
        {
            if (_lastCurveRpm is not { } accepted) return;
            if (Math.Abs(rpm - accepted) <= SmartTargetToleranceRpm)
            {
                _settledButtonTargetRpm = accepted;
                ResetFixedTargetObservation();
                return;
            }
            if (_settledButtonTargetRpm != accepted) return;
        }
        else if (_settledButtonTargetRpm == rpm)
        {
            ResetFixedTargetObservation();
            return;
        }

        if (FixedPresetForReportedTarget(rpm) is not { } observed)
        {
            if (rpm == 0) _settledButtonTargetRpm = null;
            ResetFixedTargetObservation();
            return;
        }
        if (_observedFixedTargetRpm != rpm)
        {
            _observedFixedTargetRpm = rpm;
            _observedFixedTargetStableTicks = 0;
        }
        var required = _curveActive ? 4 : FixedTargetStableTicksRequired;
        if (++_observedFixedTargetStableTicks < required) return;

        StopHostCurve();
        _physicalGearSelected = true;
        UpdateDeviceTarget(rpm);
        ShowFixedMode((byte)observed, rpm);
    }
}
