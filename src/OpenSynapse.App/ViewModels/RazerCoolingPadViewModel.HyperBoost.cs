using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private PowerSourceKind _lastPowerSource;
    private bool _hyperBoostActive;
    private RazerCoolingPadCoolingMode? _hyperBoostPreviousMode;
    private int? _hyperBoostPreviousTarget;
    private int? _hyperBoostLastRpm;
    private int? _confirmedRpm;

    public Visibility HyperBoostVisibility => FanLocked ? Visibility.Visible : Visibility.Collapsed;

    internal void SyncFanOwnership()
    {
        if (_disposed || _service is null) return;
        // A missing sample cannot give control back to a user curve.
        var active = (_getBladePerformanceMode?.Invoke() is { } mode)
            ? mode == BladePerformanceMode.Hyperboost : _hyperBoostActive;
        if (_hyperBoostActive == active && (!active || _service.HyperBoostActive)) return;

        CancelFanAutoApply();
        DiscardFixedDraft();
        ResetButtonCycle();
        ++_curveGeneration;
        _curveCancellation?.Cancel();
        _curveCancellation?.Dispose();
        _curveCancellation = new();
        // Keep the write gate closed until the ticker can restore the current profile exclusively.
        _hyperBoostActive = active;
        if (active && !_service.HyperBoostActive)
        {
            _service.HyperBoostActive = true;
            _hyperBoostLastRpm = null;
        }
        _lastCurveRpm = null;
        ResetCurveConfirmation();
        SetCurveStatus(string.Empty);
        NotifyFanOwnership();
    }

    private void NotifyFanOwnership()
    {
        OnPropertyChanged(nameof(HyperBoostVisibility));
        OnPropertyChanged(nameof(FanStatusText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(CanApplyCurve));
        OnPropertyChanged(nameof(CanEditCurvePoints));
    }

    private async Task RunHyperBoostTickAsync(int generation, CancellationToken cancellationToken)
    {
        var table = HyperBoostFanTables.For(_getBladeProductId?.Invoke() ?? 0);
        if (table.Count == 0 || _performanceMonitor is null || _service is null) return;
        var (cpu, gpu) = await _performanceMonitor.SampleTemperaturesAsync(true, true, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsBusy || !_hyperBoostActive) return;
        if (cpu is not > 0 || gpu is not > 0 || !double.IsFinite(cpu.Value) || !double.IsFinite(gpu.Value))
        {
            SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
            return;
        }
        if (_hyperBoostLastRpm is null)
        {
            var (previous, rpm) = await _service.ReadFanStateAsync(cancellationToken, checkFirmware: true);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsBusy) return;
            _hyperBoostPreviousMode = previous;
            _hyperBoostPreviousTarget = rpm ?? _confirmedRpm;
        }
        var target = HyperBoostFanTables.SelectRpm(table, cpu, gpu, _hyperBoostLastRpm);
        _hyperBoostLastRpm = target;
        await ExchangeHostTargetAsync(target, generation, cancellationToken, hyperBoost: true);
    }

    private async Task ExitHyperBoostTakeoverAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        _service!.HyperBoostActive = false;
        var previous = _hyperBoostPreviousMode;
        var target = _hyperBoostPreviousTarget;
        _hyperBoostPreviousMode = null;
        _hyperBoostPreviousTarget = _hyperBoostLastRpm = null;
        SetCurveStatus(string.Empty);
        try
        {
            if (await ApplyPersistedProfileCoreAsync(_lastPowerSource, cancellationToken, restoreFan: true)) return;
            if (FanLocked || _curveActive || _service is null) return;
            if ((previous is not null || target is not null) &&
                !await RestoreCoolingModeAsync(previous, cancellationToken, target) && !FanLocked)
                SetError(AppStrings.Text("RazerHidSettingProfileSaveRollbackFailed"));
        }
        finally
        {
            IsBusy = false;
            NotifyFanOwnership();
        }
    }
}
