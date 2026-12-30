using Wire = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire;
using Egpu = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire.Egpu;

namespace OpenSynapse.Windows.Protocols;

internal enum RazerEgpuFanMode : byte
{
    Auto = 0x00,
    Manual = 0x01,
    ForceAuto = 0x02,
}

internal enum RazerEgpuTemperatureSource
{
    Gpu,
    Chassis,
}

internal readonly record struct RazerEgpuFanCurvePoint(int TemperatureCelsius, int Rpm);

/// <summary>
/// Core X V2 thermal commands from the 0F51 rzDevice25FiverV2 bundle. The device
/// uses thermal class 0 and thermal id 6 (Fan2), with a two-byte big-endian RPM.
/// </summary>
internal static class RazerEgpuFanProtocol
{
    internal const ushort ProductId = 0x0F51;
    internal const int MinimumCurveRpm = 1000;
    internal const int MaximumCurveRpm = 2800;

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> QuietGpuCurve =
    [
        new(50, 1000),
        new(60, 1200),
        new(65, 1400),
        new(70, 1650),
        new(75, 1900),
        new(80, 2200),
        new(85, 2500),
    ];

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> BalancedGpuCurve =
    [
        new(45, 1050),
        new(55, 1300),
        new(60, 1600),
        new(65, 1900),
        new(70, 2200),
        new(75, 2450),
        new(80, 2650),
        new(85, 2800),
    ];

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> PerformanceGpuCurve =
    [
        new(40, 1200),
        new(50, 1600),
        new(60, 2000),
        new(65, 2300),
        new(70, 2500),
        new(75, 2650),
        new(80, 2750),
        new(85, 2800),
    ];

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> QuietChassisCurve =
    [
        new(30, 1000),
        new(35, 1150),
        new(40, 1300),
        new(45, 1500),
        new(50, 1750),
        new(55, 2000),
        new(60, 2250),
    ];

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> BalancedChassisCurve =
    [
        new(25, 1000),
        new(30, 1150),
        new(35, 1300),
        new(40, 1550),
        new(45, 1800),
        new(50, 2050),
        new(55, 2300),
        new(60, 2550),
    ];

    internal static readonly IReadOnlyList<RazerEgpuFanCurvePoint> PerformanceChassisCurve =
    [
        new(20, 1000),
        new(25, 1150),
        new(30, 1300),
        new(35, 1550),
        new(40, 1800),
        new(45, 2050),
        new(50, 2300),
        new(55, 2550),
        new(60, 2800),
    ];

    /// <summary>UI preset 0 is automatic; presets 1..3 are the bundle's selected-source curves.</summary>
    internal static IReadOnlyList<RazerEgpuFanCurvePoint>? CurveForPreset(
        int preset,
        RazerEgpuTemperatureSource source) =>
        source switch
        {
            RazerEgpuTemperatureSource.Gpu => preset switch
            {
                1 => QuietGpuCurve,
                2 => BalancedGpuCurve,
                3 => PerformanceGpuCurve,
                _ => null,
            },
            RazerEgpuTemperatureSource.Chassis => preset switch
            {
                1 => QuietChassisCurve,
                2 => BalancedChassisCurve,
                3 => PerformanceChassisCurve,
                _ => null,
            },
            _ => null,
        };

    internal static int ImplicitLowerTemperature(RazerEgpuTemperatureSource source) =>
        source == RazerEgpuTemperatureSource.Gpu ? 30 : 20;

    internal static byte[] CreateGetFanSpeedArguments() => Wire.Selector(Egpu.ClassId, Egpu.ThermalId);

    internal static byte[] CreateSetFanSpeedArguments(int rpm)
    {
        if (rpm is < 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(rpm));
        }

        var arguments = new byte[Wire.Value + 2];
        arguments[Wire.Class] = Egpu.ClassId;
        arguments[Wire.Id] = Egpu.ThermalId;
        RazerAccessoryProtocol.WriteUInt16BigEndian(arguments, Wire.Value, rpm);
        return arguments;
    }

    internal static byte[] CreateGetFanModeArguments() => Wire.Selector(Egpu.ClassId, Egpu.ThermalId);

    internal static byte[] CreateSetFanModeArguments(RazerEgpuFanMode mode) =>
        Wire.Selector(Egpu.ClassId, Egpu.ThermalId, (byte)mode);

    internal static byte[] CreateGetFanInformationArguments() => [Egpu.ThermalId];

    internal static byte[] CreateThermalReadingArguments() => [];

    internal static int ReadFanSpeed(ReadOnlySpan<byte> response)
    {
        var arguments = ReadArguments(response, minimumLength: Wire.Value + 2);
        if (!Wire.IsFan(arguments, Egpu.ClassId, Egpu.ThermalId))
        {
            throw new InvalidDataException("Core X V2 fan speed response has the wrong fan identity.");
        }

        return RazerAccessoryProtocol.ReadUInt16BigEndian(arguments, Wire.Value);
    }

    internal static RazerEgpuFanMode ReadFanMode(ReadOnlySpan<byte> response)
    {
        var arguments = ReadArguments(response, minimumLength: Wire.Value + 1);
        if (!Wire.IsFan(arguments, Egpu.ClassId, Egpu.ThermalId))
        {
            throw new InvalidDataException("Core X V2 fan mode response has the wrong fan identity.");
        }

        return arguments[Wire.Value] switch
        {
            (byte)RazerEgpuFanMode.Auto => RazerEgpuFanMode.Auto,
            (byte)RazerEgpuFanMode.Manual => RazerEgpuFanMode.Manual,
            (byte)RazerEgpuFanMode.ForceAuto => RazerEgpuFanMode.ForceAuto,
            _ => throw new InvalidDataException($"Core X V2 returned unsupported fan mode {arguments[Wire.Value]}."),
        };
    }

    internal static (int MinimumRpm, int MaximumRpm) ReadFanInformation(ReadOnlySpan<byte> response)
    {
        var arguments = ReadArguments(response, minimumLength: Egpu.Info.Size);
        var minimum = arguments[Egpu.Minimum] * Egpu.RangeUnit;
        var maximum = arguments[Egpu.Maximum] * Egpu.RangeUnit;
        if (minimum <= 0 || maximum <= 0 || minimum > maximum)
        {
            throw new InvalidDataException(
                $"Core X V2 returned an invalid fan range {minimum}..{maximum} RPM.");
        }

        return (minimum, maximum);
    }

    internal static double? ReadChassisTemperature(ReadOnlySpan<byte> response)
    {
        var arguments = ReadArguments(response, minimumLength: Egpu.Sensors);
        var count = arguments[Egpu.SensorCount];
        if (count == 0 || arguments.Length < count + Egpu.Sensors)
        {
            return null;
        }

        return arguments[Egpu.Sensors];
    }

    internal static int EvaluateCurve(
        IReadOnlyList<RazerEgpuFanCurvePoint> curve,
        double temperatureCelsius,
        int implicitTemperature = 20)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count == 0)
        {
            throw new ArgumentException("A fan curve needs at least one point.", nameof(curve));
        }

        for (var index = 1; index < curve.Count; index++)
        {
            if (curve[index].TemperatureCelsius <= curve[index - 1].TemperatureCelsius)
            {
                throw new ArgumentException(
                    "Fan curve temperatures must be strictly increasing.",
                    nameof(curve));
            }
        }

        // The bundle seeds GPU curves at 30 C and chassis curves at 20 C below their
        // first point, always at 1000 RPM.
        var first = curve[0];
        if (temperatureCelsius < first.TemperatureCelsius)
        {
            if (first.TemperatureCelsius <= implicitTemperature)
            {
                return MinimumCurveRpm;
            }

            var fraction = Math.Max(
                0,
                (temperatureCelsius - implicitTemperature) /
                (first.TemperatureCelsius - implicitTemperature));
            var interpolated = MinimumCurveRpm +
                ((first.Rpm - MinimumCurveRpm) * fraction);
            return Math.Max(MinimumCurveRpm, RoundRpm(interpolated));
        }

        if (temperatureCelsius == first.TemperatureCelsius)
        {
            return first.Rpm;
        }

        var last = curve[^1];
        if (temperatureCelsius >= last.TemperatureCelsius)
        {
            return last.Rpm;
        }

        for (var index = 0; index < curve.Count - 1; index++)
        {
            var left = curve[index];
            var right = curve[index + 1];
            if (temperatureCelsius <= left.TemperatureCelsius ||
                temperatureCelsius > right.TemperatureCelsius)
            {
                continue;
            }

            var span = right.TemperatureCelsius - left.TemperatureCelsius;
            var fraction = (temperatureCelsius - left.TemperatureCelsius) / span;
            return RoundRpm(left.Rpm + ((right.Rpm - left.Rpm) * fraction));
        }

        return last.Rpm;
    }

    internal static int EvaluateCurve(
        IReadOnlyList<RazerEgpuFanCurvePoint> curve,
        double temperatureCelsius,
        RazerEgpuTemperatureSource source) =>
        EvaluateCurve(curve, temperatureCelsius, ImplicitLowerTemperature(source));

    internal static int ClampRpm(int rpm, int minimumRpm, int maximumRpm)
    {
        if (minimumRpm <= 0 || maximumRpm < minimumRpm)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumRpm));
        }

        return Math.Clamp(rpm, minimumRpm, maximumRpm);
    }

    private static ReadOnlySpan<byte> ReadArguments(ReadOnlySpan<byte> response, int minimumLength)
    {
        var arguments = RazerAccessoryProtocol.Arguments(response);
        if (arguments.Length < minimumLength)
        {
            throw new InvalidDataException(
                $"Core X V2 response carried {arguments.Length} bytes; expected at least {minimumLength}.");
        }

        return arguments;
    }

    private static int RoundRpm(double value) =>
        (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
