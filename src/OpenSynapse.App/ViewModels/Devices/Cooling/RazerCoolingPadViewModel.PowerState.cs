using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private bool _isPadPoweredOn = true;

    /// <summary>
    /// The USB interface stays enumerated while the pad's physical power switch
    /// turns its fans and lighting off. Commands may still answer from the
    /// controller, so a successful 0D:81 read alone must not report it usable.
    /// </summary>
    public bool IsPoweredOn => _isPadPoweredOn;

    /// <summary>Raised on the UI thread only after a physical power-key transition.</summary>
    internal event Action<bool>? PadPowerStateChanged;

    private void OnCoolingPadPowerStateHint(string physicalDeviceKey, bool poweredOn)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(_service?.PhysicalDeviceKey, physicalDeviceKey)) return;
        void Apply()
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(_service?.PhysicalDeviceKey, physicalDeviceKey))
                _ = ApplyHardwarePowerStateAsync(poweredOn);
        }
        if (_cycleDispatcher is not { } dispatcher) return;
        if (dispatcher.HasThreadAccess) Apply();
        else dispatcher.TryEnqueue(Apply);
    }

    private async Task ApplyHardwarePowerStateAsync(bool poweredOn)
    {
        if (_disposed || _service is null) return;
        if (poweredOn && _isPadPoweredOn && IsReady) return;
        if (!poweredOn && !_isPadPoweredOn) return;
        _isPadPoweredOn = poweredOn;
        NotifyPowerStateChanged();
        if (!poweredOn)
        {
            CancelFanAutoApply();
            SetReady(false);
            PadPowerStateChanged?.Invoke(false);
            return;
        }

        // Do not mark the pad usable until a fresh target read succeeds. This
        // also lets SyncButtons and the HyperBoost owner resume on a live pad.
        if (!IsConnected) return;
        for (var attempt = 0; attempt < 30 && !_disposed && _isPadPoweredOn; attempt++)
        {
            if (!IsBusy) await RefreshAsync(CancellationToken.None);
            if (_isReady) break;
            await Task.Delay(150);
        }
        if (!_disposed && _isPadPoweredOn && IsReady)
        {
            PadPowerStateChanged?.Invoke(true);
            _ = SyncButtonsAsync(refresh: true, CancellationToken.None);
        }
    }

    private void NotifyPowerStateChanged()
    {
        OnPropertyChanged(nameof(IsPoweredOn));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanSelectLighting));
        OnPropertyChanged(nameof(CanApplyLighting));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(CanApplyCurve));
        OnPropertyChanged(nameof(CanEditCurvePoints));
    }
}
