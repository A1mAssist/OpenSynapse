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
    // A manual write or rollback revokes this evidence; a new process starts unverified.
    private static readonly HashSet<ushort> Automatic = [];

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
                var controls = report.Xtu is null ? null : CpuPowerBaselineStore.ForXtuControls(productId);
                var baseline = CpuPowerBaselineStore.ForReport(value, report);
                if (controls?.Current is null) baseline.Capture(report);
                controls?.Capture(report, original: baseline.Current);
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
        CancellationToken cancellationToken = default,
        Func<BladePerformanceMode, CancellationToken, Task>? restoreAutomaticAsync = null,
        bool replay = false, bool firmwareReset = false)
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
            LocalDiagnosticLog.Default.TryWrite("cpu-power",
                $"write pid={productId:X4} mode={mode} source={(replay ? "profile" : "ui")} auto={intent.IsAuto} " +
                $"target={(intent.IsAuto ? "EC" : $"{intent.Pl1Watts}/{intent.Pl2Watts} W")} " +
                $"before={previous.Pl1Watts}/{previous.Pl2Watts} W backend={previous.Backend} viaService={previous.XtuViaService}");
            var baseline = CpuPowerBaselineStore.ForReport(mode.Value, previous);
            var controls = previous.Xtu is null ? null : CpuPowerBaselineStore.ForXtuControls(productId);
            var saved = controls?.Current ?? baseline.Current;
            if (!intent.IsAuto || saved is null) baseline.Capture(previous);
            if (!intent.IsAuto)
            {
                Automatic.Remove(productId);
                controls?.Capture(previous, original: baseline.Current);
            }

            CpuPowerLimitReport applied;
            if (intent.IsAuto)
            {
                if ((saved ?? baseline.Current) is not { } restore || restore.Xtu.HasValue != (previous.Xtu is not null))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("CpuPowerLimitAutoBaselineMissing"));
                }

                if (previous.Backend is CpuPowerLimitBackend.IntelRapl or CpuPowerLimitBackend.RazerIntelXtu)
                {
                    var reset = false;
                    try
                    {
                        if (!firmwareReset && (!replay || !Automatic.Contains(productId)))
                        {
                            if (restoreAutomaticAsync is null)
                                throw new InvalidOperationException(AppStrings.Text("CpuPowerLimitUnavailable"));
                            reset = true;
                            await restoreAutomaticAsync(mode.Value, cancellationToken).ConfigureAwait(false);
                        }
                        // Never send either the persisted wall or a new EC snapshot to XTU.
                        var current = await ReadLimitsAsync(productId, cancellationToken).ConfigureAwait(false);
                        Validate(current, intent);
                        applied = current.Xtu is null ? current : await RazerIntelXtu.ApplyAsync(
                            current, restore, restore: true, cancellationToken, extrasOnly: true).ConfigureAwait(false);
                        if (applied.Availability != CpuPowerLimitAvailability.Available)
                            throw new InvalidOperationException(applied.Detail ?? AppStrings.Text("CpuPowerLimitUnavailable"));
                        baseline.Capture(applied);
                        controls?.Capture(applied, original: restore);
                        Automatic.Add(productId);
                    }
                    catch (Exception failure)
                    {
                        Automatic.Remove(productId);
                        if (reset)
                        {
                            try
                            {
                                var rollback = await RestoreAsync(previous, CpuPowerLimitBaseline.FromReport(previous),
                                    CancellationToken.None).ConfigureAwait(false);
                                if (rollback.Availability != CpuPowerLimitAvailability.Available)
                                    throw new IOException(rollback.Detail);
                            }
                            catch (Exception recovery)
                            {
                                throw new IOException($"{failure.Message} CPU rollback failed: {recovery.Message}", failure);
                            }
                        }
                        throw;
                    }
                }
                else applied = await RestoreAsync(previous, restore, cancellationToken).ConfigureAwait(false);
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

            LocalDiagnosticLog.Default.TryWrite("cpu-power",
                $"verified pid={productId:X4} mode={mode} auto={intent.IsAuto} read={applied.Pl1Watts}/{applied.Pl2Watts} W");
            return new CpuPowerLimitApplyResult(previous, applied with
            {
                BladeProductId = previous.BladeProductId, CanInstallXtu = previous.CanInstallXtu,
                Detail = applied.Detail ?? previous.Detail,
            });
        }
        catch (Exception error)
        {
            LocalDiagnosticLog.Default.TryWrite("cpu-power", $"write failed pid={productId:X4} mode={mode}: {error.Message}");
            throw;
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
                Automatic.Remove(report.BladeProductId);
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

    internal static async Task ResetAutomaticAsync(IRazerDeviceTelemetryReader reader,
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode, bool coolingPadConnected,
        CancellationToken token)
    {
        var before = await reader.ReadAsync(devices, token, readLighting: false);
        Check(before.BladePerformanceMode == mode && before.BladeFanMode is not null);
        var pid = devices.FirstOrDefault()?.ProductId ?? 0;
        if (mode == BladePerformanceMode.Custom)
            Check((!BladeModelCapabilities.SupportsCpuBoost(pid) || before.BladeCpuBoostMode is not null) &&
                (!BladeModelCapabilities.SupportsGpuBoost(pid) || before.BladeGpuBoostMode is not null) &&
                (!BladeModelCapabilities.SupportsMaxFan(pid) || before.BladeMaxFanMode is not null));
        var fan = before.BladeFanMode == BladeFanMode.Manual
            ? await reader.ReadBladeFanControlStateAsync(devices, token) : null;
        Check(fan is null || fan.PerformanceMode == mode && fan.Mode == before.BladeFanMode);
        try
        {
            Check(await reader.SetBladePerformanceModeAsync(devices, mode, token, coolingPadConnected) == mode);
        }
        catch (Exception failure)
        {
            try { await PreserveAsync(); }
            catch (Exception recovery)
            { throw new IOException($"{failure.Message} CPU mode recovery failed: {recovery.Message}", failure); }
            throw;
        }
        await PreserveAsync();

        async Task PreserveAsync()
        {
            // A fan mode write can reset Custom levels. Restore levels last, even
            // after a failed/cancelled EC write; each reader setter verifies its own transaction.
            List<Exception> failures = [];
            async Task Keep(Func<Task> apply)
            {
                try { await apply(); }
                catch (Exception error) { failures.Add(error); }
            }
            if (fan is not null)
                await Keep(async () =>
                {
                    var actual = await reader.SetBladeFanTargetsAsync(devices, fan.Mode, fan.CpuTargetRpm, fan.GpuTargetRpm, CancellationToken.None);
                    Check(actual.PerformanceMode == mode && actual.Mode == fan.Mode &&
                        actual.CpuTargetRpm == fan.CpuTargetRpm && actual.GpuTargetRpm == fan.GpuTargetRpm);
                });
            if (mode == BladePerformanceMode.Custom)
            {
                if (before.BladeCpuBoostMode is { } cpu)
                    await Keep(async () => Check(await reader.SetBladeCpuBoostModeAsync(devices, cpu, CancellationToken.None) == cpu));
                if (before.BladeGpuBoostMode is { } gpu)
                    await Keep(async () => Check(await reader.SetBladeGpuBoostModeAsync(devices, gpu, CancellationToken.None) == gpu));
                if (before.BladeMaxFanMode is { } maxFan)
                    await Keep(async () => Check(await reader.SetBladeMaxFanModeAsync(devices, maxFan, CancellationToken.None) == maxFan));
            }
            if (failures.Count != 0) throw new IOException(string.Join("; ", failures.Select(e => e.Message)), failures[0]);
        }
        static void Check(bool valid)
        {
            if (!valid) throw new InvalidOperationException(AppStrings.Text("CpuPowerLimitUnavailable"));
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
