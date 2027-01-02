using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    private bool _keepHyperboostWhenCoolingPadUnavailable;
    private bool _coolingPadPresenceKnown;
    private bool _padLossCustomFallbackPending;

    public bool KeepHyperboostWhenCoolingPadUnavailableEnabled =>
        _keepHyperboostWhenCoolingPadUnavailable;

    public bool CanEditHyperboostCycle => HyperboostPadPolicyAvailable;

    internal bool HyperboostPadPolicyAvailable =>
        _bladeCoolingPadConnected || PadlessHyperBoostAllowed;

    internal bool PadlessHyperBoostAllowed =>
        _keepHyperboostWhenCoolingPadUnavailable && _padlessHyperBoostAccepted;

    internal bool HyperboostOffered =>
        _blade.PerformanceModes.Contains(BladePerformanceMode.Hyperboost) &&
        (_bladeCoolingPadConnected || PadlessHyperBoostAllowed);

    internal void SyncKeepHyperboostWhenCoolingPadUnavailableSetting()
    {
        var enabled = GetActiveProfile().Shortcuts.KeepHyperboostWhenCoolingPadUnavailable;
        if (_keepHyperboostWhenCoolingPadUnavailable == enabled) return;
        _keepHyperboostWhenCoolingPadUnavailable = enabled;
        OnPropertyChanged(nameof(KeepHyperboostWhenCoolingPadUnavailableEnabled));
        OnPropertyChanged(nameof(CanEditHyperboostCycle));
        _ = SyncHyperboostPolicyAsync(fallbackWhenUnavailable: true);
    }

    internal async Task<bool> SaveKeepHyperboostWhenCoolingPadUnavailableAsync(
        bool enabled, CancellationToken cancellationToken)
    {
        if (enabled && !_padlessHyperBoostAccepted)
        {
            if (!await ConfirmPadlessHyperBoostAsync())
            {
                _diagnosticLog.TryWrite("blade-performance",
                    "Keep HyperBoost when the cooling pad is unavailable was declined: the pad-less disclaimer was dismissed.");
                return false;
            }
            _padlessHyperBoostAccepted = true;
        }
        var shortcuts = GetActiveProfile().Shortcuts;
        var previous = shortcuts.KeepHyperboostWhenCoolingPadUnavailable;
        if (previous == enabled) return true;
        shortcuts.KeepHyperboostWhenCoolingPadUnavailable = enabled;
        try
        {
            if (await SaveProfileAsync(cancellationToken))
            {
                SyncKeepHyperboostWhenCoolingPadUnavailableSetting();
                return true;
            }
        }
        catch
        {
            shortcuts.KeepHyperboostWhenCoolingPadUnavailable = previous;
            throw;
        }
        shortcuts.KeepHyperboostWhenCoolingPadUnavailable = previous;
        return false;
    }

    internal async Task SyncHyperboostPolicyAsync(bool fallbackWhenUnavailable = false)
    {
        if (!_coolingPadPresenceKnown) return;
        NotifyHyperboostAvailabilityChanged();
        if (fallbackWhenUnavailable && !HyperboostPadPolicyAvailable &&
            _blade.ConfirmedPerformanceMode == BladePerformanceMode.Hyperboost)
        {
            await PreparePadLossCustomPreferenceAsync();
            _ = RevertHyperboostToCustomAfterPadLossAsync();
        }
    }

    internal void OnCoolingPadPowerStateChanged(bool poweredOn)
    {
        if (IsDisposed) return;
        _diagnosticLog.TryWrite("blade-performance",
            $"Cooling pad physical power state: {(poweredOn ? "on" : "off")}.");
        _coolingPadMissedRefreshes = poweredOn ? 0 : 2;
        RequestDeviceRefresh();
    }

    internal void NotifyHyperboostAvailabilityChanged()
    {
        _performanceModeCards = null;
        OnPropertyChanged(nameof(HyperboostSupportedVisibility));
        OnPropertyChanged(nameof(HyperboostOptionVisibility));
        OnPropertyChanged(nameof(CanEditHyperboostCycle));
        OnPropertyChanged(nameof(HyperboostNeedsCoolingPadWarning));
        OnPropertyChanged(nameof(PerformanceModeCards));
    }

    private BladePerformanceMode PadLossFallbackTarget()
    {
        var modes = _blade.PerformanceModes;
        return modes.Contains(BladePerformanceMode.Custom) ? BladePerformanceMode.Custom :
            modes.Contains(BladePerformanceMode.Performance) ? BladePerformanceMode.Performance :
            BladePerformanceMode.Balanced;
    }

    internal async Task PreparePadLossCustomPreferenceAsync()
    {
        var target = PadLossFallbackTarget();
        try
        {
            await BladePerformanceProfileEdit.SaveModeAsync(
                PerformanceProfile(0), (byte)target, SaveProfileAsync, CancellationToken.None,
                AppStrings.Text("Text_CC12A6F5"));
            _diagnosticLog.TryWrite("blade-performance",
                $"Cooling pad fallback preference set to {target}.");
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _diagnosticLog.TryWrite("blade-performance",
                $"Cooling pad fallback preference could not be saved: {exception.Message}");
        }
    }

    private async Task RevertHyperboostToCustomAfterPadLossAsync()
    {
        if (_padLossCustomFallbackPending || IsDisposed) return;
        _padLossCustomFallbackPending = true;
        try
        {
            var target = PadLossFallbackTarget();
            var applied = await QueuePerformanceModeAsync(
                target, PerformanceRequest.PadFallback, CancellationToken.None);
            var current = _blade.ConfirmedPerformanceMode;
            if (applied || current is { } confirmed && confirmed != BladePerformanceMode.Hyperboost)
            {
                _diagnosticLog.TryWrite("blade-performance",
                    $"HyperBoost is unavailable: automatically left it for {current ?? target}.");
            }
            else
            {
                _diagnosticLog.TryWrite("blade-performance",
                    $"HyperBoost fallback to {target} was not applied; HyperBoost may still be active.");
            }
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _diagnosticLog.TryWrite("blade-performance",
                $"HyperBoost fallback to {PadLossFallbackTarget()} failed: {exception.Message}");
        }
        finally { _padLossCustomFallbackPending = false; }
    }
}
