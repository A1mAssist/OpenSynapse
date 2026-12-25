using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int ButtonCycleModes = 6;
    private const int SmartButtonStableTicksRequired = 4;
    private const int SmartTargetToleranceRpm = 150;
    private const int FixedTargetToleranceRpm = 150;
    private int? _settledButtonTargetRpm;
    private bool _buttonCycleSwitchRunning;
    private bool _smartButtonCycleEnabled;

    /// <summary>Alpha opt-in for the six-position smart/fixed button cycle.</summary>
    public bool SmartButtonCycleEnabled
    {
        get => _smartButtonCycleEnabled;
        set
        {
            if (!SetField(ref _smartButtonCycleEnabled, value)) return;
            _ = PersistSmartButtonCycleEnabledAsync();
        }
    }

    private void LoadSmartButtonCycleEnabled(bool enabled)
    {
        if (_smartButtonCycleEnabled == enabled) return;
        _smartButtonCycleEnabled = enabled;
        OnPropertyChanged(nameof(SmartButtonCycleEnabled));
    }

    private async Task PersistSmartButtonCycleEnabledAsync()
    {
        try
        {
            if (_saveProfile is null) return;
            if (!await SaveProfileAsync(
                    profile => profile.SmartButtonCycleEnabled = _smartButtonCycleEnabled,
                    CancellationToken.None))
            {
                if (!_disposed) SetError(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (!_disposed) SetError(exception.Message);
        }
    }

    /// <summary>
    /// The original software adds the three firmware curves after the physical
    /// button's own fixed-only cycle: Low -> Mid -> High -> Quiet -> Balanced ->
    /// Performance -> Low. The firmware owner record is the current gear after
    /// that takeover; the Synapse owner keeps its last fixed preset.
    /// </summary>
    private int? CurrentButtonCycleIndex()
    {
        if (_curveActive)
        {
            return (int)_activeCurveMode + 3;
        }
        return SelectedFanControlIndex == 0 ? SelectedFixedModeIndex : null;
    }

    /// <summary>Arm the next mode target so our own ramp is not mistaken for a button press.</summary>
    private void ExpectButtonCycleTarget(int rpm)
    {
        _awaitingFixedTargetRpm = rpm;
        _awaitingFixedTargetAt = Environment.TickCount64;
        _settledButtonTargetRpm = null;
        ResetFixedTargetObservation();
    }

    /// <summary>
    /// One-second target observation. In a fixed gear 0D:81 settles on the
    /// selected target, so a change after settling is the physical button. In a
    /// smart gear 0D:81 is a noisy measured speed around the host target; there
    /// the button is visible only when the firmware lands on one of its fixed
    /// presets. OpenSynapse then takes the same ownership handoff as the
    /// original software by writing the next six-position gear to owner 0.
    /// </summary>
    private async Task<bool> PollPhysicalButtonAsync(CancellationToken cancellationToken)
    {
        if (_disposed || _service is not { } service || IsBusy || FanLocked || !_hasFixedMode || !IsConnected)
        {
            return false;
        }
        if (_activeCustomCurve.Count > 0 && _smartButtonCycleEnabled) return false;
        var before = CurrentButtonCycleIndex();
        if (before is null) return false;

        int targetRpm;
        try
        {
            targetRpm = await service.ReadTargetRpmAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return false;
        }

        if (_disposed || service != _service || IsBusy || FanLocked || !IsConnected) return false;
        if (_activeCustomCurve.Count > 0 && _smartButtonCycleEnabled) return false;
        var current = CurrentButtonCycleIndex();
        if (current != before) return false;

        // Keep the fixed-mode readout live. Smart curves already show their
        // accepted host target and must not be overwritten by a ramp sample.
        if (!_curveActive) UpdateDeviceTarget(targetRpm, clearFixedModeStatus: false);

        if (!_smartButtonCycleEnabled)
        {
            await PollFirmwareFixedCycleAsync(targetRpm, cancellationToken);
            return false;
        }

        if (_curveActive)
        {
            return await PollSmartButtonAsync(current.Value, targetRpm, cancellationToken);
        }

        if (_awaitingFixedTargetRpm is { } expected)
        {
            if (Math.Abs(targetRpm - expected) <= FixedTargetToleranceRpm)
            {
                _awaitingFixedTargetRpm = null;
                _settledButtonTargetRpm = expected;
                ResetFixedTargetObservation();
                return false;
            }
            if (Environment.TickCount64 - _awaitingFixedTargetAt < FixedTargetAwaitTimeoutMs) return false;
            _awaitingFixedTargetRpm = null;
            _settledButtonTargetRpm = null;
        }

        if (_settledButtonTargetRpm is { } settled)
        {
            if (Math.Abs(targetRpm - settled) <= FixedTargetToleranceRpm) return false;
            _settledButtonTargetRpm = null;
            LocalDiagnosticLog.Default.TryWrite(
                "cooling-pad",
                $"button cycle detected in fixed mode: target={targetRpm} RPM was settled at {settled}; current={current.Value}");
            return await AdvanceButtonCycleAsync(current.Value, cancellationToken);
        }

        if (_observedFixedTargetRpm == targetRpm)
        {
            _observedFixedTargetStableTicks++;
        }
        else
        {
            _observedFixedTargetRpm = targetRpm;
            _observedFixedTargetStableTicks = 1;
        }
        if (_observedFixedTargetStableTicks < FixedTargetStableTicksRequired) return false;

        // If a commanded ramp did not reach its exact echo (for example a slow
        // ramp timed out), adopt the settled reading as the new baseline. Do not
        // turn that into a button event; only a later change from the baseline
        // is a button event in a fixed gear.
        _settledButtonTargetRpm = targetRpm;
        ResetFixedTargetObservation();
        return false;
    }

    /// <summary>
    /// Alpha off: leave the firmware's native Low/Mid/High button loop alone and
    /// only make the UI show the fixed preset the firmware has settled on.
    /// </summary>
    private async Task PollFirmwareFixedCycleAsync(int targetRpm, CancellationToken cancellationToken)
    {
        if (_awaitingFixedTargetRpm is { } expected)
        {
            if (Math.Abs(targetRpm - expected) <= FixedTargetToleranceRpm)
            {
                _awaitingFixedTargetRpm = null;
                _settledButtonTargetRpm = expected;
                ResetFixedTargetObservation();
                return;
            }
            if (Environment.TickCount64 - _awaitingFixedTargetAt < FixedTargetAwaitTimeoutMs) return;
            _awaitingFixedTargetRpm = null;
            _settledButtonTargetRpm = null;
        }

        if (_settledButtonTargetRpm is { } settled && Math.Abs(targetRpm - settled) <= FixedTargetToleranceRpm) return;
        if (_curveActive && _lastCurveRpm is { } host && Math.Abs(targetRpm - host) <= SmartTargetToleranceRpm) return;

        if (_observedFixedTargetRpm == targetRpm) _observedFixedTargetStableTicks++;
        else
        {
            _observedFixedTargetRpm = targetRpm;
            _observedFixedTargetStableTicks = 1;
        }
        var required = _curveActive ? SmartButtonStableTicksRequired : FixedTargetStableTicksRequired;
        if (_observedFixedTargetStableTicks < required) return;
        if (FixedPresetForReportedTarget(targetRpm) is not { } observed) return;

        ResetFixedTargetObservation();
        var suppress = _suppressFanAutoApply;
        _suppressFanAutoApply = true;
        try
        {
            if (_curveActive) StopHostCurve();
            StoreFixedPresetRpm(observed, targetRpm);
            UpdateDeviceTarget(targetRpm, clearFixedModeStatus: false);
            ShowFixedMode((byte)observed, targetRpm);
            _settledButtonTargetRpm = targetRpm;
            SetError(string.Empty);
        }
        finally
        {
            _suppressFanAutoApply = suppress;
        }
    }

    private async Task<bool> PollSmartButtonAsync(int currentIndex, int targetRpm, CancellationToken cancellationToken)
    {
        // A normal host-controlled target (and the ramp close to it) can coincide
        // with a fixed preset RPM, for example Performance 2700 equals High.
        // Ignore that part of the ramp. A physical press leaves the host target
        // for a fixed preset well outside this tolerance.
        if (_lastCurveRpm is not { } hostTarget ||
            Math.Abs(targetRpm - hostTarget) <= SmartTargetToleranceRpm)
        {
            ResetFixedTargetObservation();
            return false;
        }

        if (FixedPresetForReportedTarget(targetRpm) is not { } observedPreset)
        {
            ResetFixedTargetObservation();
            return false;
        }

        if (_observedFixedTargetRpm == targetRpm)
        {
            _observedFixedTargetStableTicks++;
        }
        else
        {
            _observedFixedTargetRpm = targetRpm;
            _observedFixedTargetStableTicks = 1;
        }
        if (_observedFixedTargetStableTicks < SmartButtonStableTicksRequired) return false;

        ResetFixedTargetObservation();
        LocalDiagnosticLog.Default.TryWrite(
            "cooling-pad",
            $"button cycle detected in smart mode: target={targetRpm} RPM matches fixed {observedPreset}; current={currentIndex}");
        return await AdvanceButtonCycleAsync(currentIndex, cancellationToken);
    }

    private async Task<bool> AdvanceButtonCycleAsync(int currentIndex, CancellationToken cancellationToken)
    {
        if (_buttonCycleSwitchRunning || _service is not { } service) return false;
        _buttonCycleSwitchRunning = true;
        var switched = false;
        try
        {
            var next = (currentIndex + 1) % ButtonCycleModes;
            if (next is 0 or 1 or 2)
            {
                var mode = (RazerCoolingPadFixedMode)next;
                var targetRpm = FixedPresetRpmFor(mode);
                var actual = await service.SetFixedModeFromButtonCycleAsync(mode, targetRpm, cancellationToken);
                if (_disposed || service != _service || FanLocked) return false;
                StopHostCurve();
                SelectedFanControlIndex = 0;
                StoreFixedPresetRpm(mode, actual.Rpm);
                UpdateDeviceTarget(actual.Rpm, clearFixedModeStatus: false);
                ShowFixedMode((byte)mode, actual.Rpm);
                ExpectButtonCycleTarget(actual.Rpm);
                SetError(string.Empty);
                switched = true;
            }
            else
            {
                var mode = (RazerCoolingPadCurveMode)(next - 3);
                await service.SetSmartModeFromButtonCycleAsync((RazerCoolingPadSmartMode)next, cancellationToken);
                if (_disposed || service != _service || FanLocked) return false;
                var source = (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex;
                SelectedCurveModeIndex = (int)mode + 1;
                ActivateSmartCurve((int)mode + 1, source);
                ClearDeviceTarget();
                SetError(string.Empty);
                _awaitingFixedTargetRpm = null;
                _settledButtonTargetRpm = null;
                ResetFixedTargetObservation();
                switched = true;
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (_disposed || service != _service) return false;
            SetError(exception.Message);
        }
        finally
        {
            _buttonCycleSwitchRunning = false;
        }
        return switched;
    }
}
