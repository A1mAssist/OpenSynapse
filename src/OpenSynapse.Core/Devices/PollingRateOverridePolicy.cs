namespace OpenSynapse.Core.Devices;

public enum PollingRateOverrideKind
{
    None,
    Fullscreen,
    InGame,
}

public readonly record struct PollingRateOverrideDecision(
    int? WriteRate,
    bool CaptureCurrent,
    bool Applied,
    PollingRateOverrideKind AppliedKind,
    int? AppliedRate)
{
    public static PollingRateOverrideDecision None =>
        new(null, false, false, PollingRateOverrideKind.None, null);
}

/// <summary>
/// Combines the two host-side polling-rate signals without losing the rate that
/// was present before the first override. In-game has priority over fullscreen;
/// leaving the game while fullscreen remains active falls back to the fullscreen
/// target, and leaving both restores the captured base rate.
/// </summary>
public static class PollingRateOverridePolicy
{
    public static PollingRateOverrideDecision Decide(
        bool gameRunning,
        bool fullscreen,
        bool applied,
        PollingRateOverrideKind appliedKind,
        int? appliedRate,
        bool configChanged,
        int? normalRate,
        int? fullscreenRate,
        int? inGameRate,
        bool inGameSupported,
        int? captured,
        int? current)
    {
        var desiredKind = PollingRateOverrideKind.None;
        int? desiredRate = null;
        if (gameRunning && inGameSupported && inGameRate is int gameTarget)
        {
            desiredKind = PollingRateOverrideKind.InGame;
            desiredRate = gameTarget;
        }
        else if (fullscreen && fullscreenRate is int fullscreenTarget)
        {
            desiredKind = PollingRateOverrideKind.Fullscreen;
            desiredRate = fullscreenTarget;
        }

        if (desiredKind != PollingRateOverrideKind.None && desiredRate is int target)
        {
            if (!applied)
            {
                return current == target
                    ? new(null, true, true, desiredKind, target)
                    : new(target, true, true, desiredKind, target);
            }

            if ((appliedKind != desiredKind || appliedRate != target || configChanged) &&
                current != target)
            {
                return new(target, false, true, desiredKind, target);
            }

            return new(null, false, true, desiredKind, target);
        }

        if (!applied || (captured ?? normalRate) is not int restore)
        {
            return PollingRateOverrideDecision.None;
        }

        return current == restore
            ? new(null, false, false, PollingRateOverrideKind.None, null)
            : new(restore, false, false, PollingRateOverrideKind.None, null);
    }
}
