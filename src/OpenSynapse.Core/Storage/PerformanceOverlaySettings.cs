using System.Text.Json.Serialization;

namespace OpenSynapse.Core.Storage;

[Flags]
public enum PerformanceOverlayMetric
{
    None = 0,
    PerformanceMode = 1,
    CpuTemperature = 1 << 1,
    CpuPower = 1 << 2,
    CpuUsage = 1 << 3,
    CpuClock = 1 << 4,
    GpuTemperature = 1 << 5,
    GpuPower = 1 << 6,
    GpuUsage = 1 << 7,
    GpuClock = 1 << 8,
    Memory = 1 << 9,
    VideoMemory = 1 << 10,
    CpuFan = 1 << 11,
    GpuFan = 1 << 12,
    MemoryClock = 1 << 13,
    CpuVoltage = 1 << 14,
    CpuLimits = 1 << 15,
    All = (1 << 16) - 1,
}

public enum PerformanceOverlayLayout
{
    CompactGrid,
    HorizontalLongBar,
}

public sealed record PerformanceOverlayBatteryPreference(string Key, string Name);

public sealed record PerformanceOverlaySettings
{
    public const int MinimumScale = 90;
    public const int MaximumScale = 160;
    private const PerformanceOverlayMetric BladeMetrics = PerformanceOverlayMetric.PerformanceMode |
        PerformanceOverlayMetric.CpuFan | PerformanceOverlayMetric.GpuFan;

    public PerformanceOverlayMetric Metrics { get; init; } = CompactMetrics;
    public PerformanceOverlayLayout Layout { get; init; } = PerformanceOverlayLayout.CompactGrid;
    public bool ShowGraph { get; init; }
    public int ScalePercent { get; init; } = 100;
    public int BackgroundTransparencyPercent { get; init; } = 10;
    /// <summary>Custom card text color as <c>#RRGGBB</c>; null keeps the default white text.</summary>
    public string? TextColor { get; init; }
    public List<PerformanceOverlayBatteryPreference> Batteries { get; init; } = [];

    private const PerformanceOverlayMetric CompactMetrics = BladeMetrics |
        PerformanceOverlayMetric.CpuTemperature | PerformanceOverlayMetric.CpuClock |
        PerformanceOverlayMetric.GpuTemperature | PerformanceOverlayMetric.GpuClock |
        PerformanceOverlayMetric.Memory | PerformanceOverlayMetric.MemoryClock;

    [JsonIgnore] public bool IsEmpty => Metrics == PerformanceOverlayMetric.None && !ShowGraph && Batteries.Count == 0;
    [JsonIgnore] public bool NeedsSystemTelemetry => ShowGraph || (Metrics & ~BladeMetrics) != 0;
    [JsonIgnore] public bool NeedsBladeReadouts => (Metrics & BladeMetrics) != 0;

    public bool Shows(PerformanceOverlayMetric metric) => (Metrics & metric) != 0;

    public static PerformanceOverlaySettings Preset(bool detailed) => new()
    {
        Metrics = detailed ? PerformanceOverlayMetric.All : CompactMetrics,
        ShowGraph = detailed,
    };

    public PerformanceOverlaySettings Normalize() => this with
    {
        Metrics = Metrics & PerformanceOverlayMetric.All,
        Layout = Enum.IsDefined(Layout) ? Layout : PerformanceOverlayLayout.CompactGrid,
        ScalePercent = Math.Clamp(ScalePercent, MinimumScale, MaximumScale),
        BackgroundTransparencyPercent = Math.Clamp(BackgroundTransparencyPercent, 0, 100),
        TextColor = NormalizeTextColor(TextColor),
        Batteries = (Batteries ?? []).OfType<PerformanceOverlayBatteryPreference>()
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .Select(item => new PerformanceOverlayBatteryPreference(
                item.Key.Trim(), string.IsNullOrWhiteSpace(item.Name) ? item.Key.Trim() : item.Name.Trim()))
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToList(),
    };

    /// <summary>Validates the saved color so an unparsable legacy value falls back to the default white text.</summary>
    public static bool TryGetTextColor(string? value, out byte red, out byte green, out byte blue)
    {
        red = green = blue = 0;
        var hex = value?.Trim().TrimStart('#');
        if (hex is null || hex.Length != 6 ||
            !byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out red) ||
            !byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out green) ||
            !byte.TryParse(hex[4..], System.Globalization.NumberStyles.HexNumber, null, out blue)) return false;
        return true;
    }

    private static string? NormalizeTextColor(string? value) => TryGetTextColor(value, out var red, out var green, out var blue)
        ? $"#{red:X2}{green:X2}{blue:X2}" : null;
}
