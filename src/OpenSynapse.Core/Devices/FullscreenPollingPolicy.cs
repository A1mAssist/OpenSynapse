namespace OpenSynapse.Core.Devices;

public readonly record struct FullscreenPollingDecision(
    int? WriteRate,
    bool CaptureCurrent,
    bool Applied)
{
    public static FullscreenPollingDecision None => new(null, false, false);
}

/// <summary>
/// Decides what one fullscreen sample does to one device. The runtime owns the
/// captured rate and the applied flag; this policy only answers "write what, and
/// what should the state become".
/// </summary>
public static class FullscreenPollingPolicy
{
    public static FullscreenPollingDecision Decide(
        bool fullscreen,
        bool applied,
        bool configChanged,
        int? fullscreenRate,
        int? captured,
        int? normalRate,
        int? current)
    {
        var decision = PollingRateOverridePolicy.Decide(
            gameRunning: false,
            fullscreen,
            applied,
            applied ? PollingRateOverrideKind.Fullscreen : PollingRateOverrideKind.None,
            applied ? fullscreenRate : null,
            configChanged,
            normalRate,
            fullscreenRate,
            inGameRate: null,
            inGameSupported: false,
            captured,
            current);
        return new FullscreenPollingDecision(
            decision.WriteRate,
            decision.CaptureCurrent,
            decision.Applied);
    }
}
