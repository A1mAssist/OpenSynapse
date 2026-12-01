using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Devices;

public readonly record struct BladePowerModeChange(BladePerformanceMode? Blade = null, WindowsPowerMode? Windows = null);

public sealed class BladePowerModeLink
{
    private (BladePerformanceMode Blade, WindowsPowerMode Windows, bool OnAc)? _previous;
    private bool _enabled;

    public void Reset() { _previous = null; _enabled = false; }

    public void AcceptWindows(WindowsPowerMode mode)
    {
        if (_previous is { } previous) _previous = (previous.Blade, mode, previous.OnAc);
    }

    public void AcceptBlade(BladePerformanceMode mode)
    {
        if (_previous is { } previous) _previous = (mode, previous.Windows, previous.OnAc);
    }

    public BladePowerModeChange Observe(BladePerformanceMode blade, WindowsPowerMode windows, bool onAc,
        BladePowerModeSettings settings, IReadOnlyList<BladePerformanceMode> available, bool preferBlade = false)
    {
        var previous = _previous;
        _previous = (blade, windows, onAc);
        var starting = !_enabled;
        _enabled = settings.Enabled;
        if (!settings.Enabled) return default;
        // A supply change selects another Windows preference; it is not a user mode change.
        if (starting || previous is null || previous.Value.OnAc != onAc || preferBlade || previous.Value.Blade != blade)
            return settings.Forward.GetValueOrDefault(blade) is { } target && target != windows
                ? new(Windows: target) : default;
        return previous.Value.Windows != windows && settings.ReverseTarget(windows, available) is { } reverse && reverse != blade
            ? new(Blade: reverse) : default;
    }
}
