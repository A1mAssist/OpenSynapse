using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int SmartTargetToleranceRpm = 150;
    private int? _settledButtonTargetRpm;
    private long _buttonHintAt;
    private bool _smartButtonCycleEnabled;
    private bool _physicalGearSelected;

    public bool SmartButtonCycleEnabled
    {
        get => _smartButtonCycleEnabled;
        set
        {
            if (value == _smartButtonCycleEnabled) return;
            if (!CanApply)
            {
                OnPropertyChanged();
                return;
            }
            _ = PersistSmartButtonCycleEnabledAsync(value);
        }
    }

    private void LoadSmartButtonCycleEnabled(bool enabled)
    {
        if (!SetField(ref _smartButtonCycleEnabled, enabled, nameof(SmartButtonCycleEnabled))) return;
        ResetFixedTargetObservation();
        Interlocked.Exchange(ref _buttonHintAt, 0);
    }

    private async Task PersistSmartButtonCycleEnabledAsync(bool enabled)
    {
        IsBusy = true;
        var context = EditContext;
        var saved = false;
        var document = _getProfile?.Invoke();
        var power = _lastPowerSource switch
        {
            PowerSourceKind.FullPowerAdapter => document?.PluggedIn.CoolingPad,
            PowerSourceKind.LowPowerAdapter => document?.LowPowerAdapter.CoolingPad,
            PowerSourceKind.Battery => document?.OnBattery.CoolingPad,
            _ => null,
        };
        bool? previous = null;
        try
        {
            LoadSmartButtonCycleEnabled(enabled);
            await _curveTask;
            if (_disposed || !Equals(context, EditContext)) return;
            if (power?.SmartButtonCycleEnabled is { } overridden && _saveProfile is not null)
            {
                previous = overridden;
                power.SmartButtonCycleEnabled = enabled;
                saved = await _saveProfile(CancellationToken.None);
            }
            else saved = await SaveProfileAsync(profile => profile.SmartButtonCycleEnabled = enabled, CancellationToken.None);
            if (_disposed || !Equals(context, EditContext)) return;
            if (saved && !enabled && _physicalGearSelected && _curveActive)
            {
                StopCurveAndSelectManual();
                ClearDeviceTarget();
            }
            SetError(saved ? string.Empty : AppStrings.Text("RazerHidSettingProfileSaveFailed"));
        }
        catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
        {
            if (!_disposed && Equals(context, EditContext)) SetError(error.Message);
        }
        finally
        {
            if (!saved && power is not null && previous.HasValue) power.SmartButtonCycleEnabled = previous;
            if (!saved && !_disposed) LoadSmartButtonCycleEnabled(!enabled);
            IsBusy = false;
        }
    }

    private void OnCoolingPadCycleHint(string physicalDeviceKey)
    {
        if (!string.IsNullOrEmpty(physicalDeviceKey) &&
            StringComparer.OrdinalIgnoreCase.Equals(_service?.PhysicalDeviceKey, physicalDeviceKey))
            Interlocked.Exchange(ref _buttonHintAt, Environment.TickCount64);
    }

    private void ResetButtonCycle()
    {
        _awaitingFixedTargetRpm = _settledButtonTargetRpm = null;
        ResetFixedTargetObservation();
        Interlocked.Exchange(ref _buttonHintAt, 0);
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
        var hint = Interlocked.Read(ref _buttonHintAt);
        var required = hint != 0 && Environment.TickCount64 - hint <= 4000 ? 2 :
            _curveActive ? 4 : FixedTargetStableTicksRequired;
        if (++_observedFixedTargetStableTicks < required) return;

        var current = _curveActive ? (int)_activeCurveMode + 3 : SelectedFixedModeIndex;
        var source = _curveActive ? _activeCurveSource : (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex;
        var advance = _smartButtonCycleEnabled && _hasFirmwareMode && _performanceMonitor is not null &&
            (_curveActive || _settledButtonTargetRpm is { } settled &&
             FixedPresetForReportedTarget(settled) == (RazerCoolingPadFixedMode)current && (int)observed == (current + 1) % 3);
        StopHostCurve();
        _physicalGearSelected = true;
        UpdateDeviceTarget(rpm);
        ShowFixedMode((byte)observed, rpm);
        if (advance) await AdvanceButtonCycleAsync((current + 1) % 6, rpm, source, context, token);
    }

    private async Task AdvanceButtonCycleAsync(int next, int observedRpm, RazerCoolingPadTemperatureSource source,
        object context, CancellationToken token)
    {
        var service = _service!;
        bool Current() => !_disposed && !FanLocked && Equals(context, EditContext);
        IsBusy = true;
        RazerCoolingPadService.FanState previous = default;
        var rollback = false;
        try
        {
            int? target = null;
            if (next >= 3)
            {
                var (cpu, gpu) = await _performanceMonitor!.SampleTemperaturesAsync(
                    source != RazerCoolingPadTemperatureSource.Gpu, source != RazerCoolingPadTemperatureSource.Cpu, token);
                if (!Current()) return;
                target = RazerCoolingPadCurve.TargetRpm((RazerCoolingPadCurveMode)(next - 3), source, cpu, gpu);
                if (target is null)
                {
                    SetError(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                    return;
                }
            }

            previous = await service.ReadFanStateAsync(token);
            if (!Current() || previous.Target != observedRpm || !previous.CanRestore) return;
            if (next < 3)
            {
                var mode = (RazerCoolingPadFixedMode)next;
                await service.SetFixedModeFromButtonCycleAsync(mode, _savedGearRpms[next], previous, token);
                rollback = true;
                if (!Current()) return;
                SetError(string.Empty);
                await RefreshTargetAfterModeChangeAsync(service, token, mode);
                if (!Current()) return;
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
            rollback = false;
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (Current()) SetError(error.Message);
        }
        finally
        {
            if (rollback && !FanLocked && service == _service)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var restored = await RestoreCoolingModeAsync(previous.Mode, cleanup.Token, previous.Target);
                if (Current())
                {
                    if (!restored) SetError(AppStrings.Text("RazerHidSettingProfileSaveRollbackFailed"));
                    else if (FixedPresetForReportedTarget(observedRpm) is { } gear) ShowFixedMode((byte)gear, observedRpm);
                }
            }
            IsBusy = false;
        }
    }
}
