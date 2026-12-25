namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int FanAutoApplyDelayMs = 350;
    private bool _suppressFanAutoApply;
    private CancellationTokenSource? _fanAutoApplyCts;

    /// <summary>Coalesce slider, selector and curve-grid edits into one auto-apply.</summary>
    private void ScheduleFanAutoApply()
    {
        if (_disposed || _suppressFanAutoApply || IsBusy || _buttonCycleSwitchRunning ||
            !IsReady || !CanApply)
        {
            return;
        }

        _fanAutoApplyCts?.Cancel();
        var cts = new CancellationTokenSource();
        _fanAutoApplyCts = cts;
        _ = RunFanAutoApplyAsync(cts);
    }

    private async Task RunFanAutoApplyAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(FanAutoApplyDelayMs, cts.Token);
            while (!_disposed && !cts.IsCancellationRequested && IsConnected && !FanLocked)
            {
                if (IsBusy || _buttonCycleSwitchRunning)
                {
                    await Task.Delay(100, cts.Token);
                    continue;
                }
                if (!IsReady) return;
                if (SelectedFanControlIndex == 1) await ApplyCurveAsync(cts.Token);
                else await ApplyFixedModeCoreAsync(cts.Token);
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_fanAutoApplyCts, cts)) _fanAutoApplyCts = null;
            cts.Dispose();
        }
    }
}
