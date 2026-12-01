using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.Storage;

public enum WindowsPowerMode { BestEfficiency, Balanced, BestPerformance }

public sealed record BladeModeHotkey(uint Modifiers, uint VirtualKey, BladePerformanceMode? Mode);

public sealed class BladePowerModeSettings
{
    public bool Enabled { get; set; }
    public Dictionary<BladePerformanceMode, WindowsPowerMode?> Forward { get; set; } = new()
    {
        [BladePerformanceMode.Silent] = WindowsPowerMode.BestEfficiency,
        [BladePerformanceMode.BatterySaver] = WindowsPowerMode.BestEfficiency,
        [BladePerformanceMode.Balanced] = WindowsPowerMode.Balanced,
        [BladePerformanceMode.BalancedDc] = WindowsPowerMode.Balanced,
        [BladePerformanceMode.Gaming] = WindowsPowerMode.BestPerformance,
        [BladePerformanceMode.Performance] = WindowsPowerMode.BestPerformance,
        [BladePerformanceMode.Custom] = WindowsPowerMode.BestPerformance,
        [BladePerformanceMode.Hyperboost] = WindowsPowerMode.BestPerformance,
    };
    public Dictionary<WindowsPowerMode, BladePerformanceMode> Reverse { get; set; } = [];
    public List<BladeModeHotkey> Hotkeys { get; set; } = [];

    public BladePowerModeSettings Clone() => new()
    {
        Enabled = Enabled, Forward = new(Forward), Reverse = new(Reverse), Hotkeys = [.. Hotkeys],
    };

    public BladePerformanceMode? ReverseTarget(WindowsPowerMode mode, IReadOnlyList<BladePerformanceMode> available)
    {
        if (Reverse.TryGetValue(mode, out var configured))
            return available.Contains(configured) ? configured : null;
        BladePerformanceMode[] preferred = mode switch
        {
            WindowsPowerMode.BestEfficiency => [BladePerformanceMode.Silent, BladePerformanceMode.BatterySaver, BladePerformanceMode.Balanced],
            WindowsPowerMode.Balanced => [BladePerformanceMode.Balanced, BladePerformanceMode.BalancedDc],
            _ => [BladePerformanceMode.Performance, BladePerformanceMode.Custom, BladePerformanceMode.Gaming],
        };
        return preferred.Where(available.Contains).Select(value => (BladePerformanceMode?)value).FirstOrDefault();
    }

    public void Validate()
    {
        if (Forward is null || Reverse is null || Hotkeys is null ||
            Forward.Any(pair => !Enum.IsDefined(pair.Key) || pair.Value is { } mode && !Enum.IsDefined(mode)) ||
            Reverse.Any(pair => !Enum.IsDefined(pair.Key) || !Enum.IsDefined(pair.Value)))
            throw new InvalidDataException("Invalid performance mode mapping.");
        if (Hotkeys.Any(key => key is null || !IsValidHotkey(key) || key.Mode is { } mode && !Enum.IsDefined(mode)) ||
            Hotkeys.GroupBy(key => (key.Modifiers, key.VirtualKey)).Any(group => group.Count() > 1) ||
            Hotkeys.GroupBy(key => key.Mode).Any(group => group.Count() > 1))
            throw new InvalidDataException("Invalid or duplicate performance mode hotkey.");
    }

    public static bool IsValidHotkey(BladeModeHotkey key) =>
        key.Modifiers <= 15 && (key.Modifiers & 11) != 0 &&
        key.VirtualKey is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x70 and <= 0x87;
}
