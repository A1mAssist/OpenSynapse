using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.Profiles;

public readonly record struct CpuPowerLimitProfileIntent(
    bool IsAuto,
    double Pl1Watts,
    double Pl2Watts,
    IntelXtuSettings? Xtu = null);

public enum CpuPowerLimitIntentValidation
{
    Valid,
    Unavailable,
    Locked,
    OutOfRange,
    Pl2BelowPl1,
    SeparateUnsupported,
    XtuUnsupported,
    XtuUnavailable,
}

/// <summary>
/// One CPU power-limit intent for a profile layer. A layer either carries both
/// new values, an explicit Auto pair, or the legacy single value; consumers
/// select the first layer that has an intent so mixed fields never borrow a
/// lower layer's half.
/// </summary>
public static class CpuPowerLimitProfile
{
    public static CpuPowerLimitProfileIntent? Read(BladeProfileSettings? settings)
    {
        if (settings is null)
        {
            return null;
        }

        var hasNew = settings.CpuPowerLimitPl1Watts is not null ||
            settings.CpuPowerLimitPl2Watts is not null;
        if (!hasNew)
        {
            if (settings.CpuPowerLimitWatts == 0)
            {
                return new(true, 0, 0);
            }

            return Legacy(settings.CpuPowerLimitWatts) is { } old
                ? new(false, old.Pl1, old.Pl2)
                : null;
        }

        var legacy = Legacy(settings.CpuPowerLimitWatts);
        var pl1 = Positive(settings.CpuPowerLimitPl1Watts);
        var pl2 = Positive(settings.CpuPowerLimitPl2Watts);
        if (pl1 is null && pl2 is null)
        {
            return new(true, 0, 0, settings.CpuPowerXtu);
        }

        var resolvedPl1 = pl1 ?? legacy?.Pl1 ?? pl2!.Value;
        var resolvedPl2 = pl2 ?? legacy?.Pl2 ?? resolvedPl1;
        return new(false, resolvedPl1, resolvedPl2, settings.CpuPowerXtu);
    }

    public static void Write(
        BladeProfileSettings settings,
        CpuPowerLimitProfileIntent intent)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.CpuPowerLimitWatts = null;
        settings.CpuPowerLimitPl1Watts = intent.IsAuto ? 0 : intent.Pl1Watts;
        settings.CpuPowerLimitPl2Watts = intent.IsAuto ? 0 : intent.Pl2Watts;
        // An empty XTU block binds Auto to this backend without retaining manual values.
        settings.CpuPowerXtu = intent.IsAuto && intent.Xtu.HasValue ? new IntelXtuSettings() : intent.Xtu;
    }

    public static void Restore(
        BladeProfileSettings settings,
        CpuPowerLimitProfileIntent? intent)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (intent is { } value)
        {
            Write(settings, value);
            return;
        }

        settings.CpuPowerLimitWatts = null;
        settings.CpuPowerLimitPl1Watts = null;
        settings.CpuPowerLimitPl2Watts = null;
        settings.CpuPowerXtu = null;
    }

    public static CpuPowerLimitIntentValidation Validate(
        CpuPowerLimitProfileIntent intent,
        CpuPowerLimitReport report)
    {
        if (intent.Xtu.HasValue && report.Xtu is null)
            return CpuPowerLimitIntentValidation.XtuUnavailable;

        if (report.Availability != CpuPowerLimitAvailability.Available)
        {
            return CpuPowerLimitIntentValidation.Unavailable;
        }

        if (report.IsLocked)
        {
            return CpuPowerLimitIntentValidation.Locked;
        }

        if (intent.Xtu is { } settings && report.Xtu?.Supports(settings) != true)
            return CpuPowerLimitIntentValidation.XtuUnsupported;

        if (intent.IsAuto)
        {
            return CpuPowerLimitIntentValidation.Valid;
        }

        if (!double.IsFinite(intent.Pl1Watts) ||
            !double.IsFinite(intent.Pl2Watts) ||
            intent.Pl1Watts > CpuPowerLimit.MaximumWatts || intent.Pl2Watts > CpuPowerLimit.MaximumWatts ||
            intent.Pl1Watts < report.MinimumWatts ||
            intent.Pl2Watts < (report.Xtu is { } shortWall ? (double)shortWall.MinPl2 : report.MinimumWatts) ||
            intent.Pl1Watts > (report.Xtu is { } longWall ? (double)longWall.MaxPl1 : report.MaximumWatts) ||
            intent.Pl2Watts > report.MaximumWatts)
        {
            return CpuPowerLimitIntentValidation.OutOfRange;
        }

        if (intent.Pl2Watts < intent.Pl1Watts)
        {
            return CpuPowerLimitIntentValidation.Pl2BelowPl1;
        }

        return !report.SupportsSeparateLimits &&
            Math.Abs(intent.Pl2Watts - intent.Pl1Watts) >
            Math.Max(0.05, report.StepWatts / 2)
                ? CpuPowerLimitIntentValidation.SeparateUnsupported
                : CpuPowerLimitIntentValidation.Valid;
    }

    private static (double Pl1, double Pl2)? Legacy(int? watts) =>
        watts is > 0
            ? (watts.Value, Math.Min(watts.Value + 15, CpuPowerLimit.MaximumWatts))
            : null;

    private static double? Positive(double? watts) =>
        watts is > 0 ? watts : null;
}
