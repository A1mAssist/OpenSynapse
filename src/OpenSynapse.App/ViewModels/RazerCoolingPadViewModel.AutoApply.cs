namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int FanAutoApplyDelayMs = 350;
    private bool _suppressFanAutoApply;
    private (CancellationTokenSource Cts, object Context)? _pendingFanEdit;

    private bool EditingCustomCurve => SelectedFanControlIndex == 1 && SelectedCurveModeIndex == 4;
    private bool HasPendingCustomCurve => _pendingFanEdit is { } edit && EditingCustomCurve &&
        Equals(edit.Context, EditContext);

    private void CancelFanAutoApply()
    {
        _pendingFanEdit?.Cts.Cancel();
        _pendingFanEdit = null;
    }

    private void ScheduleCustomCurveEdit()
    {
        if (EditingCustomCurve) ScheduleFanAutoApply(allowWhileBusy: true);
    }

    /// <summary>Coalesce slider, selector and curve-grid edits into one auto-apply.</summary>
    private void ScheduleFanAutoApply(bool allowWhileBusy = false)
    {
        if (_suppressFanAutoApply || !(allowWhileBusy ? CanEditCurvePoints : CanApply)) return;

        CancelFanAutoApply();
        var cts = new CancellationTokenSource();
        var context = EditContext;
        _pendingFanEdit = (cts, context);
        _ = RunFanAutoApplyAsync(cts, context);
    }

    private async Task RunFanAutoApplyAsync(CancellationTokenSource cts, object context)
    {
        var control = SelectedFanControlIndex;
        var gear = SelectedFixedModeIndex;
        var fixedRpm = FixedPresetRpmFor(Gears[gear]);
        var settled = _curveActive ? null : _settledButtonTargetRpm;
        var curve = SelectedCurveModeIndex;
        var source = SelectedCurveSourceIndex;
        try
        {
            await Task.Delay(FanAutoApplyDelayMs, cts.Token);
            while (IsBusy) await Task.Delay(100, cts.Token);
            if (cts.IsCancellationRequested || !CanApply || !Equals(context, EditContext) ||
                control != SelectedFanControlIndex || gear != SelectedFixedModeIndex ||
                curve != SelectedCurveModeIndex || source != SelectedCurveSourceIndex) return;

            // From here the write/save transaction owns cancellation and rollback.
            _pendingFanEdit = null;
            if (control == 1) await ApplyCurveAsync(cts.Token);
            else await ApplyFixedModeCoreAsync(fixedRpm, cts.Token, settled);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (!_disposed) SetError(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_pendingFanEdit?.Cts, cts)) _pendingFanEdit = null;
            cts.Dispose();
        }
    }
}
