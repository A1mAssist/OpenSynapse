using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

internal readonly record struct CpuPowerLimitApplyResult(
    CpuPowerLimitReport Previous,
    CpuPowerLimitReport Applied);

/// <summary>
/// The one path that turns a profile intent into a hardware write. Device-page
/// edits, profile replay and resume replay all pass through here so validation,
/// mode baselines and readback can never disagree.
/// </summary>
internal static class CpuPowerLimitApplication
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<CpuPowerLimitReport> ReadAsync(
        ushort productId,
        BladePerformanceMode? mode,
        bool captureBaseline,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await ReadLimitsAsync(productId, cancellationToken).ConfigureAwait(false);
            if (captureBaseline && report.Availability == CpuPowerLimitAvailability.Available &&
                mode is { } value)
            {
                CpuPowerBaselineStore.ForReport(value, report).Capture(report);
            }

            return report;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<CpuPowerLimitReport> ReadLimitsAsync(ushort productId, CancellationToken token)
    {
        var report = await RazerIntelXtu.ReadAsync(productId, token).ConfigureAwait(false);
        return report.XtuMachineServiceRequired
            ? report with { Detail = AppStrings.Text("CpuCurveServiceMissing") } : report;
    }

    // Shared hardware writer; the user-facing command above is the registered setting.
    [NotProfileScoped]
    public static async Task<CpuPowerLimitApplyResult> ApplyAsync(
        ushort productId,
        BladePerformanceMode? mode,
        CpuPowerLimitProfileIntent intent,
        CancellationToken cancellationToken = default)
    {
        var started = Environment.TickCount64;
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var acquired = Environment.TickCount64;
        try
        {
            if (mode is null)
            {
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitUnavailable"));
            }

            var previous = await ReadLimitsAsync(productId, cancellationToken).ConfigureAwait(false);
            var elapsed = Environment.TickCount64 - acquired;
            if (acquired - started + elapsed >= 500)
                LocalDiagnosticLog.Default.TryWrite("cpu-power",
                    $"apply pid={productId:X4} mode={mode} queueMs={acquired - started} readMs={elapsed} backend={previous.Backend}");
            Validate(previous, intent);
            var baseline = CpuPowerBaselineStore.ForReport(mode.Value, previous);
            baseline.Capture(previous);

            CpuPowerLimitReport applied;
            if (intent.IsAuto)
            {
                if (baseline.Current is not { } restore || restore.Xtu.HasValue != (previous.Xtu is not null))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("CpuPowerLimitAutoBaselineMissing"));
                }

                applied = await RestoreAsync(previous, restore, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (previous.Xtu is not null)
            {
                applied = await RazerIntelXtu.ApplyAsync(previous,
                    new CpuPowerLimitBaseline(intent.Pl1Watts, intent.Pl2Watts, Xtu: intent.Xtu),
                    restore: false, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                applied = await CpuPowerLimitBroker.ApplyAsync(
                        new CpuPowerLimit(
                            intent.Pl1Watts,
                            intent.Pl2Watts,
                            CpuPowerLimit.MinimumTimeSeconds,
                            CpuPowerLimit.MaximumTimeSeconds),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (applied.Availability != CpuPowerLimitAvailability.Available)
            {
                throw new InvalidOperationException(
                    applied.Detail ?? AppStrings.Text("CpuPowerLimitUnavailable"));
            }

            return new CpuPowerLimitApplyResult(previous, applied with
            {
                BladeProductId = previous.BladeProductId, CanInstallXtu = previous.CanInstallXtu,
                Detail = applied.Detail ?? previous.Detail,
            });
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Task<CpuPowerLimitReport> RestoreAsync(CpuPowerLimitReport report,
        CpuPowerLimitBaseline baseline, CancellationToken token) => report.Xtu is not null
        ? RazerIntelXtu.ApplyAsync(report, baseline, restore: true, token)
        : CpuPowerLimitBroker.RestoreAsync(baseline, token);

    public static async Task RestoreReportBestEffortAsync(
        CpuPowerLimitReport report,
        CancellationToken cancellationToken = default)
    {
        if (report.Availability != CpuPowerLimitAvailability.Available)
        {
            return;
        }

        try
        {
            // A canceled caller still needs the hardware rolled back.
            await Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await RestoreAsync(report,
                        CpuPowerLimitBaseline.FromReport(report),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        }
        catch (Exception error)
        {
            LocalDiagnosticLog.Default.TryWrite("cpu-power", $"rollback {report.Backend} failed: {error.Message}");
        }
    }

    internal static void Validate(
        CpuPowerLimitReport report,
        CpuPowerLimitProfileIntent intent)
    {
        switch (CpuPowerLimitProfile.Validate(intent, report))
        {
            case CpuPowerLimitIntentValidation.Valid:
                return;
            case CpuPowerLimitIntentValidation.Unavailable:
                throw new InvalidOperationException(
                    report.Detail ?? AppStrings.Text("CpuPowerLimitUnavailable"));
            case CpuPowerLimitIntentValidation.Locked:
                throw new InvalidOperationException(AppStrings.Text("CpuPowerLimitLocked"));
            case CpuPowerLimitIntentValidation.OutOfRange:
            case CpuPowerLimitIntentValidation.Pl2BelowPl1:
                throw new InvalidOperationException(AppStrings.FormatText(
                    "CpuPowerLimitInvalid",
                    report.MinimumWatts, report.ManualPl1Maximum(),
                    report.Xtu is { } x ? (double)x.MinPl2 : report.MinimumWatts, report.ManualPl2Maximum()));
            case CpuPowerLimitIntentValidation.SeparateUnsupported:
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitSeparateUnsupported"));
            case CpuPowerLimitIntentValidation.XtuUnsupported:
                throw new InvalidOperationException(AppStrings.Text("CpuXtuUnsupported"));
            case CpuPowerLimitIntentValidation.XtuUnavailable:
                throw new InvalidOperationException((AppStrings.Text("CpuXtuUnavailable") + " " + report.Detail).TrimEnd());
            default:
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitUnavailable"));
        }
    }
}
