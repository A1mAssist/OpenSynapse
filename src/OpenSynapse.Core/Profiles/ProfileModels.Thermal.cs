using System.Globalization;

namespace OpenSynapse.Core.Profiles;

/// <summary>One host-evaluated PWM duty point. Original hardware samples CPU temperature.</summary>
public sealed class ThermalCurvePointProfile
{
    public int TemperatureCelsius { get; set; }
    public int DutyPercent { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(TemperatureCelsius, 0, 100, nameof(TemperatureCelsius));
        MouseProfileSettings.ValidatePercent(DutyPercent, nameof(DutyPercent));
    }

    internal ThermalCurvePointProfile Clone() => new()
    {
        TemperatureCelsius = TemperatureCelsius,
        DutyPercent = DutyPercent,
    };
}

public sealed class ThermalPortProfileSettings
{
    public string? Mode { get; set; }
    public bool? IndicatorEnabled { get; set; }
    public int? ManualDutyPercent { get; set; }
    public List<ThermalCurvePointProfile>? Curve { get; set; }

    internal void ApplySafeDefaults()
    {
        if (!string.IsNullOrWhiteSpace(Mode))
        {
            var normalized = Mode.Trim().ToUpperInvariant();
            if (!RazerPwmThermalDefaults.Modes.Contains(normalized))
            {
                throw new InvalidDataException("PWM fan mode is not recognized.");
            }
            Mode = normalized;
        }
        else
        {
            Mode = null;
        }
        IndicatorEnabled ??= true;
        MouseProfileSettings.ValidatePercent(ManualDutyPercent, nameof(ManualDutyPercent));
        if (Curve is null)
        {
            return;
        }
        if (Curve.Count != RazerPwmThermalDefaults.CurvePointCount ||
            Curve.Any(point => point is null))
        {
            throw new InvalidDataException(
                $"A PWM fan curve needs exactly {RazerPwmThermalDefaults.CurvePointCount} points.");
        }
        for (var index = 0; index < Curve.Count; index++)
        {
            Curve[index].ApplySafeDefaults();
            if (index > 0 &&
                Curve[index].TemperatureCelsius <= Curve[index - 1].TemperatureCelsius)
            {
                throw new InvalidDataException(
                    "PWM fan curve temperatures must be strictly increasing.");
            }
        }
    }

    internal ThermalPortProfileSettings Clone() => new()
    {
        Mode = Mode,
        IndicatorEnabled = IndicatorEnabled,
        ManualDutyPercent = ManualDutyPercent,
        Curve = Curve?.Select(point => point.Clone()).ToList(),
    };
}

/// <summary>
/// PWM PC Fan Controller (0F3C) settings. The vendor application evaluates the
/// curve on the host and writes percentage duty through 0D:0D, so these values
/// are persisted per device and replayed by the host runtime.
/// </summary>
public sealed class ThermalProfileSettings
{
    public int? ActivePort { get; set; }
    public bool? PortsLinked { get; set; }
    public Dictionary<string, ThermalPortProfileSettings>? Ports { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(
            ActivePort,
            1,
            RazerPwmThermalDefaults.PortCount,
            nameof(ActivePort));
        if (Ports is null)
        {
            return;
        }

        var normalizedPorts = new Dictionary<string, ThermalPortProfileSettings>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var (key, settings) in Ports)
        {
            if (settings is null ||
                !int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port is < 1 or > RazerPwmThermalDefaults.PortCount)
            {
                throw new InvalidDataException("PWM fan ports are numbered 1 through 8.");
            }
            settings.ApplySafeDefaults();
            normalizedPorts[port.ToString(CultureInfo.InvariantCulture)] = settings;
        }
        Ports = normalizedPorts;
    }

    internal ThermalProfileSettings Clone()
    {
        var clone = new ThermalProfileSettings
        {
            ActivePort = ActivePort,
            PortsLinked = PortsLinked,
        };
        if (Ports is not null)
        {
            clone.Ports = Ports.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Clone(),
                StringComparer.OrdinalIgnoreCase);
        }
        return clone;
    }
}

/// <summary>Host-only physical button mappings for Monitor Stand Chroma 0F59/0F5A.</summary>
public sealed class MonitorStandProfileSettings
{
    public string? ShortPressAction { get; set; }
    public string? MacroId { get; set; }
    public string? ApplicationPath { get; set; }

    internal void ApplySafeDefaults()
    {
        if (!string.IsNullOrWhiteSpace(ShortPressAction))
        {
            ShortPressAction = RazerMonitorStandDefaults.ModeFor(ShortPressAction);
        }
        if (MacroId is { Length: > 128 })
        {
            throw new InvalidDataException("Monitor stand macro id is too long.");
        }
        if (ApplicationPath is { Length: > 2048 })
        {
            throw new InvalidDataException("Monitor stand application path is too long.");
        }
    }

    internal MonitorStandProfileSettings Clone() => new()
    {
        ShortPressAction = ShortPressAction,
        MacroId = MacroId,
        ApplicationPath = ApplicationPath,
    };
}

/// <summary>Vendor defaults and curve semantics verified against 0F3C main + shared chunk 5380.</summary>
public static class RazerPwmThermalDefaults
{
    public const int PortCount = 8;
    public const int CurvePointCount = 9;
    public const int DefaultManualDutyPercent = 66;
    public const string DefaultMode = "NORMAL";

    public static readonly string[] Modes =
        ["QUIET", "NORMAL", "PERFORMANCE", "MANUAL", "ADVANCED"];

    private static readonly (int Temperature, int Duty)[] DefaultCurve =
    [
        (20, 33), (30, 33), (40, 50), (50, 66), (60, 75),
        (70, 85), (80, 95), (90, 100), (100, 100),
    ];

    public static ThermalProfileSettings Create()
    {
        var settings = new ThermalProfileSettings
        {
            ActivePort = 1,
            PortsLinked = false,
            Ports = [],
        };
        for (var port = 1; port <= PortCount; port++)
        {
            settings.Ports[port.ToString(CultureInfo.InvariantCulture)] =
                new ThermalPortProfileSettings
                {
                    Mode = DefaultMode,
                    IndicatorEnabled = true,
                    ManualDutyPercent = DefaultManualDutyPercent,
                    Curve = DefaultCurve.Select(point => new ThermalCurvePointProfile
                    {
                        TemperatureCelsius = point.Temperature,
                        DutyPercent = point.Duty,
                    }).ToList(),
                };
        }
        return settings;
    }

    /// <summary>Fills omitted legacy fields with vendor defaults and validates the result.</summary>
    public static ThermalProfileSettings Normalize(ThermalProfileSettings? source)
    {
        var defaults = Create();
        var normalized = source?.Clone() ?? defaults;
        normalized.ActivePort ??= defaults.ActivePort;
        normalized.PortsLinked ??= defaults.PortsLinked;
        normalized.Ports ??= [];
        for (var port = 1; port <= PortCount; port++)
        {
            var key = port.ToString(CultureInfo.InvariantCulture);
            if (!normalized.Ports.TryGetValue(key, out var current))
            {
                normalized.Ports[key] = defaults.Ports![key].Clone();
                continue;
            }
            current.Mode = string.IsNullOrWhiteSpace(current.Mode)
                ? defaults.Ports![key].Mode
                : current.Mode.Trim().ToUpperInvariant();
            current.IndicatorEnabled ??= true;
            current.ManualDutyPercent ??= DefaultManualDutyPercent;
            current.Curve ??= defaults.Ports![key].Curve!.Select(point => point.Clone()).ToList();
        }
        normalized.ApplySafeDefaults();
        if (normalized.PortsLinked == true)
        {
            var active = PortSettings(normalized, normalized.ActivePort.GetValueOrDefault(1));
            for (var port = 1; port <= PortCount; port++)
            {
                if (port == normalized.ActivePort.GetValueOrDefault(1)) continue;
                normalized.Ports[port.ToString(CultureInfo.InvariantCulture)] = active.Clone();
            }
        }
        return normalized;
    }

    public static ThermalPortProfileSettings PortSettings(ThermalProfileSettings settings, int port)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (port is < 1 or > PortCount)
            throw new ArgumentOutOfRangeException(nameof(port));
        return settings.Ports![port.ToString(CultureInfo.InvariantCulture)];
    }

    public static bool IsExplicitlyConfigured(ThermalProfileSettings? settings) =>
        settings is not null &&
        (settings.Ports is { Count: > 0 } ||
         settings.ActivePort is not null ||
         settings.PortsLinked is not null);

    /// <summary>
    /// Original host scheduler chooses the first point whose temperature is strictly
    /// above CPU temp. For temperatures above the final point, hold the highest point
    /// instead of letting an undefined lookup stop the fan.
    /// </summary>
    public static int EvaluateCurve(
        IReadOnlyList<ThermalCurvePointProfile> curve,
        double temperatureCelsius)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (!double.IsFinite(temperatureCelsius))
        {
            throw new ArgumentOutOfRangeException(nameof(temperatureCelsius));
        }
        if (curve.Count == 0) throw new ArgumentException("A curve needs points.", nameof(curve));
        var ordered = curve.OrderBy(point => point.TemperatureCelsius).ToArray();
        foreach (var point in ordered)
        {
            if (point.TemperatureCelsius > temperatureCelsius)
            {
                return Math.Clamp(point.DutyPercent, 0, 100);
            }
        }
        return Math.Clamp(ordered[^1].DutyPercent, 0, 100);
    }
}

public static class RazerMonitorStandDefaults
{
    public const int ButtonKeyCode = 92;
    public const int LongPressMilliseconds = 3000;
    public static readonly string[] Actions = ["Default", "Macro", "Application"];

    public static string ModeFor(string? action)
    {
        var normalized = (action ?? string.Empty).Trim();
        if (normalized.Equals("CycleQuickEffect", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Default", StringComparison.OrdinalIgnoreCase))
        {
            return "Default";
        }
        if (normalized.Equals("Macro", StringComparison.OrdinalIgnoreCase)) return "Macro";
        if (normalized.Equals("Application", StringComparison.OrdinalIgnoreCase)) return "Application";
        throw new InvalidDataException("Monitor stand button action is not recognized.");
    }

    public static MonitorStandProfileSettings Normalize(MonitorStandProfileSettings? source)
    {
        var normalized = source?.Clone() ?? new MonitorStandProfileSettings();
        normalized.ShortPressAction = string.IsNullOrWhiteSpace(normalized.ShortPressAction)
            ? "Default"
            : ModeFor(normalized.ShortPressAction);
        normalized.MacroId = string.IsNullOrWhiteSpace(normalized.MacroId)
            ? null
            : normalized.MacroId.Trim();
        normalized.ApplicationPath = string.IsNullOrWhiteSpace(normalized.ApplicationPath)
            ? null
            : normalized.ApplicationPath.Trim();
        normalized.ApplySafeDefaults();
        return normalized;
    }

    public static bool IsExplicitlyConfigured(MonitorStandProfileSettings? settings) =>
        settings is not null &&
        (settings.ShortPressAction is not null ||
         settings.MacroId is not null ||
         settings.ApplicationPath is not null);
}
