namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int FanAutoApplyDelayMs = 350;
    private bool _suppressFanAutoApply;
    private CancellationTokenSource? _fanAutoApplyCts;

    private void CancelFanAutoApply()
    {
        _fanAutoApplyCts?.Cancel();
        _fanAutoApplyCts = null;
    }

    private void ScheduleCustomCurveEdit()
    {
        if (SelectedFanControlIndex == 1 && SelectedCurveModeIndex == 4) ScheduleFanAutoApply(allowWhileBusy: true);
    }

    /// <summary>Coalesce slider, selector and curve-grid edits into one auto-apply.</summary>
    private void ScheduleFanAutoApply(bool allowWhileBusy = false)
    {
        // Curve editors stay live during an in-flight save. Keep a newer edit
        // pending; RunFanAutoApplyAsync waits for IsBusy to clear before writing.
        var canSchedule = allowWhileBusy ? IsConnected && !_disposed && !FanLocked : CanApply;
        if (_suppressFanAutoApply || !canSchedule) return;

        _fanAutoApplyCts?.Cancel();
        var cts = new CancellationTokenSource();
        _fanAutoApplyCts = cts;
        _ = RunFanAutoApplyAsync(cts);
    }

    private async Task RunFanAutoApplyAsync(CancellationTokenSource cts)
    {
        var context = EditContext;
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
            _fanAutoApplyCts = null;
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
            if (ReferenceEquals(_fanAutoApplyCts, cts)) _fanAutoApplyCts = null;
            cts.Dispose();
        }
    }
}
