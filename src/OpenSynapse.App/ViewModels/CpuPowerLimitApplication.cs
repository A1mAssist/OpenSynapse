using OpenSynapse.Core.Devices;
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
        BladePerformanceMode? mode,
        bool captureBaseline,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await CpuPowerLimitBroker.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (captureBaseline && report.Availability == CpuPowerLimitAvailability.Available &&
                mode is { } value)
            {
                CpuPowerBaselineStore.ForMode(value).Capture(report);
            }

            return report;
        }
        finally
        {
            Gate.Release();
        }
    }

    // Shared hardware writer; the user-facing command above is the registered setting.
    [NotProfileScoped]
    public static async Task<CpuPowerLimitApplyResult> ApplyAsync(
        BladePerformanceMode? mode,
        CpuPowerLimitProfileIntent intent,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await CpuPowerLimitBroker.ReadAsync(cancellationToken).ConfigureAwait(false);
            Validate(previous, intent);
            if (mode is null)
            {
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitUnavailable"));
            }

            var baseline = mode is { } value
                ? CpuPowerBaselineStore.ForMode(value)
                : null;
            baseline?.Capture(previous);

            CpuPowerLimitReport applied;
            if (intent.IsAuto)
            {
                if (baseline?.Current is not { } restore)
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("CpuPowerLimitAutoBaselineMissing"));
                }

                applied = await CpuPowerLimitBroker
                    .RestoreAsync(restore, cancellationToken)
                    .ConfigureAwait(false);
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

            return new CpuPowerLimitApplyResult(previous, applied);
        }
        finally
        {
            Gate.Release();
        }
    }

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
                await CpuPowerLimitBroker.RestoreAsync(
                        CpuPowerLimitBaseline.FromReport(report),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        }
        catch
        {
            // The caller is already handling the save/write failure that caused the rollback.
        }
    }

    private static void Validate(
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
                    report.MinimumWatts,
                    report.MaximumWatts));
            case CpuPowerLimitIntentValidation.SeparateUnsupported:
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitSeparateUnsupported"));
            default:
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitUnavailable"));
        }
    }
}
