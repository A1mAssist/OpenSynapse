using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App;

/// <summary>
/// Predicts the next value of the Blade shortcuts from already-bound UI state so
/// the OSD can report the target before the device operation acquires its gate.
/// The confirmed completion event still publishes the actual result.
/// </summary>
internal static class BladeShortcutFeedback
{
    internal static BladePerformanceMode? NextPerformanceMode(MainViewModel viewModel)
    {
        var blade = viewModel.Blade;
        var modes = blade.PerformanceModes;
        if (!blade.CanWritePerformanceMode || blade.ConfirmedPerformanceMode is not { } previous || modes.Count == 0)
        {
            return null;
        }

        HashSet<BladePerformanceMode> cycleModes = [.. blade.PerformanceCycleModes];
        if (!modes.Contains(BladePerformanceMode.Hyperboost) ||
            !PowerSourceResolver.IsVerifiedFullPower(blade.CurrentPowerSourceEvidence) ||
            (blade.HyperboostNeedsCoolingPadWarning && !blade.PadlessHyperBoostAccepted))
        {
            cycleModes.Remove(BladePerformanceMode.Hyperboost);
            if (cycleModes.Count == 0) cycleModes.Add(BladePerformanceMode.Performance);
        }
        cycleModes.RemoveWhere(mode => !modes.Contains(mode));
        if (cycleModes.Count == 0) cycleModes.Add(modes[0]);
        var visible = blade.PerformanceModeIndex >= 0 && blade.PerformanceModeIndex < modes.Count
            ? modes[blade.PerformanceModeIndex]
            : previous;
        return BladePerformanceModeCycle.GetNext(visible, modes, cycleModes);
    }

    internal static int? NextRefreshRate(MainViewModel viewModel)
    {
        var display = viewModel.Display;
        if (!display.CanSetInternalDisplayRefreshRate ||
            display.Controller is null ||
            display.InternalDisplayRefreshRates.Count == 0)
        {
            return null;
        }

        var configured = viewModel.InternalDisplayRefreshRateCycleHertz;
        IReadOnlySet<int> includedRates = configured is { Count: > 0 }
            ? configured
            : display.InternalDisplayRefreshRates.ToHashSet();
        return BladePerformanceModeCycle.GetNext(
            display.ConfirmedRefreshRateHertz,
            display.InternalDisplayRefreshRates,
            includedRates);
    }
}
