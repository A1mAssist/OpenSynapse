using System.Collections.Concurrent;
using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

/// <summary>
/// The only trusted firmware wall for one performance mode. A report's Firmware*
/// fields are whatever the register held when the process opened, so they cannot
/// undo a limit this process already applied.
/// </summary>
internal sealed class CpuPowerBaselineStore
{
    private const string FileVersion = "v3";
    private static readonly CpuPowerBaselineStore Default =
        new(AppDataPaths.Combine("cpu-power-baseline.txt"));
    private static readonly ConcurrentDictionary<BladePerformanceMode, CpuPowerBaselineStore> Stores = new();
    private static readonly ConcurrentDictionary<(BladePerformanceMode Mode, ushort Pid), CpuPowerBaselineStore> XtuStores = new();
    private static readonly ConcurrentDictionary<ushort, CpuPowerBaselineStore> XtuControls = new();
    private readonly string _filePath;
    private readonly string? _fallbackPath;
    private readonly CpuPowerBaselineStore? _firmware;
    private CpuPowerLimitBaseline? _saved;
    private readonly object _gate = new();

    internal static CpuPowerBaselineStore Instance => Default;

    public static CpuPowerBaselineStore ForMode(BladePerformanceMode? mode) =>
        mode is { } value
            ? Stores.GetOrAdd(value, Create)
            : Default;

    internal static CpuPowerBaselineStore ForReport(BladePerformanceMode mode, CpuPowerLimitReport report) =>
        report.Xtu is null ? ForMode(mode) : XtuStores.GetOrAdd((mode, report.BladeProductId),
            key => new(AppDataPaths.Combine($"cpu-power-xtu-{key.Pid:X4}-{Slug(key.Mode)}.txt"),
                firmware: ForMode(key.Mode)));

    internal static CpuPowerBaselineStore ForXtuControls(ushort pid) => XtuControls.GetOrAdd(pid,
        key => new(AppDataPaths.Combine($"cpu-power-xtu-{key:X4}-controls.txt")));

    public CpuPowerLimitBaseline? Current => _saved is { } saved ? WithFirmwareWalls(saved) : null;

    internal CpuPowerBaselineStore(string filePath, string? fallbackPath = null, CpuPowerBaselineStore? firmware = null)
    {
        _filePath = filePath;
        _fallbackPath = fallbackPath;
        _firmware = firmware;
        _saved = Read();
    }

    // XTU may have captured a transient limit. Keep its tuning controls, not its watts,
    // once the same mode has a firmware baseline (possibly captured later this session).
    private CpuPowerLimitBaseline WithFirmwareWalls(CpuPowerLimitBaseline saved) =>
        saved.Xtu.HasValue && _firmware?._saved is
            { Xtu: null, StapmWatts: null, SlowWatts: null, FastWatts: null } walls
            ? saved with { Pl1Watts = walls.Pl1Watts, Pl2Watts = walls.Pl2Watts } : saved;

    /// <summary>Records the first trusted wall for this mode and never overwrites it (INV-07).</summary>
    public void Capture(CpuPowerLimitReport report, bool allowCapture = true, CpuPowerLimitBaseline? original = null)
    {
        lock (_gate)
        {
            if (!allowCapture ||
                _saved is not null ||
                report.Availability != CpuPowerLimitAvailability.Available ||
                (report.Xtu is not null && report.IsLocked) ||
                !IsPlausible(report))
            {
                return;
            }

            var baseline = WithFirmwareWalls(original ?? CpuPowerLimitBaseline.FromReport(report));
            _saved = baseline;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                File.WriteAllText(_filePath, Format(baseline));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or
                    System.Security.SecurityException or NotSupportedException)
            {
                // The in-memory baseline still restores this session; a later launch retries.
            }
        }
    }

    private static CpuPowerBaselineStore Create(BladePerformanceMode mode) =>
        new(
            AppDataPaths.Combine($"cpu-power-baseline-{Slug(mode)}.txt"),
            mode switch
            {
                BladePerformanceMode.Hyperboost =>
                    AppDataPaths.Combine("cpu-power-baseline-hyperboost.txt"),
                BladePerformanceMode.Balanced =>
                    AppDataPaths.Combine("cpu-power-baseline.txt"),
                _ => null,
            });

    private static string Slug(BladePerformanceMode mode) => mode switch
    {
        BladePerformanceMode.Balanced => "balanced",
        BladePerformanceMode.Gaming => "gaming",
        BladePerformanceMode.Performance => "performance",
        BladePerformanceMode.BatterySaver => "battery-saver",
        BladePerformanceMode.Custom => "custom",
        BladePerformanceMode.Silent => "silent",
        BladePerformanceMode.BalancedDc => "balanced-dc",
        BladePerformanceMode.Hyperboost => "hyperboost",
        _ => "default",
    };

    private static string Format(CpuPowerLimitBaseline baseline) => baseline.Xtu is not null
        ? System.Text.Json.JsonSerializer.Serialize(baseline) : string.Create(
        CultureInfo.InvariantCulture,
        $"{FileVersion} {baseline.Pl1Watts} {baseline.Pl2Watts} " +
        $"{Nullable(baseline.StapmWatts)} {Nullable(baseline.SlowWatts)} {Nullable(baseline.FastWatts)}");

    private static string Nullable(double? value) =>
        value is { } watts ? watts.ToString("R", CultureInfo.InvariantCulture) : "-";

    private CpuPowerLimitBaseline? Read()
    {
        var own = Read(_filePath);
        if (own is not null || _fallbackPath is null)
        {
            return own;
        }

        return Read(_fallbackPath);
    }

    private static CpuPowerLimitBaseline? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path);
            if (text.StartsWith('{'))
            {
                var baseline = System.Text.Json.JsonSerializer.Deserialize<CpuPowerLimitBaseline>(text);
                return baseline.Xtu is { } settings &&
                    settings.WindowSeconds is not (<= 0 or > IntelXtuState.MaxWindowSeconds) &&
                    settings.OffsetMillivolts is not (< IntelXtuState.MinOffsetMillivolts or > 0) &&
                    IsPlausible(baseline.Pl1Watts, baseline.Pl2Watts, null, null, null) ? baseline : null;
            }
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var version = parts.Length > 0 ? parts[0] : null;
            if (version == FileVersion && parts.Length == 6)
            {
                return TryParse(parts, 1, out var pl1, out var pl2) &&
                    TryParseOptional(parts[3], out var stapm) &&
                    TryParseOptional(parts[4], out var slow) &&
                    TryParseOptional(parts[5], out var fast) &&
                    IsPlausible(pl1, pl2, stapm, slow, fast)
                        ? new CpuPowerLimitBaseline(pl1, pl2, stapm, slow, fast)
                        : null;
            }

            if (version == "v2" && parts.Length == 3 &&
                TryParse(parts, 1, out var oldPl1, out var oldPl2) &&
                IsPlausible(oldPl1, oldPl2, null, null, null))
            {
                return new CpuPowerLimitBaseline(oldPl1, oldPl2);
            }

            return null;
        }
        catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or
                System.Security.SecurityException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryParse(string[] parts, int offset, out double pl1, out double pl2)
    {
        pl1 = 0;
        pl2 = 0;
        return double.TryParse(parts[offset], NumberStyles.Float, CultureInfo.InvariantCulture, out pl1) &&
            double.TryParse(parts[offset + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out pl2);
    }

    private static bool TryParseOptional(string text, out double? value)
    {
        value = null;
        if (StringComparer.Ordinal.Equals(text, "-"))
        {
            return true;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool IsPlausible(CpuPowerLimitReport report) =>
        IsPlausible(report.Pl1Watts, report.Pl2Watts,
            report.StapmWatts, report.SlowWatts, report.FastWatts);

    // 0.06 W was the old Ryzen decode bug; it must not become an 8 W Auto restore.
    private static bool IsPlausible(
        double pl1,
        double pl2,
        double? stapm,
        double? slow,
        double? fast) =>
        double.IsFinite(pl1) &&
        double.IsFinite(pl2) &&
        pl1 >= CpuPowerLimit.MinimumWatts &&
        pl2 >= CpuPowerLimit.MinimumWatts &&
        pl1 <= CpuPowerLimit.MaximumRestoreWatts &&
        pl2 <= CpuPowerLimit.MaximumRestoreWatts &&
        IsPlausibleOptional(stapm) &&
        IsPlausibleOptional(slow) &&
        IsPlausibleOptional(fast);

    private static bool IsPlausibleOptional(double? watts) =>
        watts is null ||
        double.IsFinite(watts.Value) &&
        watts.Value >= CpuPowerLimit.MinimumWatts &&
        watts.Value <= CpuPowerLimit.MaximumRestoreWatts;
}
