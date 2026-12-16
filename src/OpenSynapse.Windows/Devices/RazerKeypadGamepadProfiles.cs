using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerAnalogCurvePoint(int Input, int Output);

public enum RazerAnalogCurveMode
{
    Linear = 0,
    Official = 1,
    Custom = 2,
}

public static class RazerAnalogCurve
{
    public const int MinimumPoints = 2;
    public const int MaximumPoints = 8;
    public const double MaximumDeadZonePercent = 95;

    /// <summary>
    /// Synapse's analogV1 controller curve is stated in millimetres:
    /// (1.5,0), (2.2,85), (2.9,170), (3.6,255). Its reported lookup index is
    /// round(round(25.5 / 2.1, 2) * (x - 1.5) / 0.1), producing 0, 85, 170, 255.
    /// The runtime works in report-depth units 0..255, so the same curve is
    /// represented at those four depth indices.
    /// </summary>
    public static readonly RazerAnalogCurvePoint[] OfficialPoints =
    [
        new(0, 0),
        new(85, 85),
        new(170, 170),
        new(255, 255),
    ];

    public static byte Evaluate(
        RazerAnalogCurveMode mode,
        IReadOnlyList<RazerAnalogCurvePoint>? points,
        byte input,
        double deadZonePercent)
    {
        if (input == 0) return 0;
        var normalized = ApplyDeadZone(input, deadZonePercent);
        if (normalized <= 0) return 0;
        var x = normalized * 255d;
        var value = mode switch
        {
            RazerAnalogCurveMode.Linear => x,
            RazerAnalogCurveMode.Official => EvaluatePoints(OfficialPoints, x),
            RazerAnalogCurveMode.Custom => EvaluatePoints(points, x),
            _ => x,
        };
        return ToByte(value);
    }

    public static short ToSignedAxis(byte output, bool positive)
    {
        // Synapse uses Math.floor(y * (positive ? 32767 : -32768) / 255).
        var scale = positive ? 32767d : -32768d;
        var value = Math.Floor(output * scale / 255d);
        return (short)Math.Clamp(value, short.MinValue, short.MaxValue);
    }

    public static bool TryValidatePoints(
        IReadOnlyList<RazerAnalogCurvePoint>? points,
        out string? error)
    {
        if (points is null)
        {
            error = "A custom curve needs at least two points.";
            return false;
        }

        if (points.Count is < MinimumPoints or > MaximumPoints)
        {
            error = $"A custom curve needs {MinimumPoints} to {MaximumPoints} points.";
            return false;
        }

        RazerAnalogCurvePoint? previous = null;
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            if (point is null)
            {
                error = "Curve points cannot be empty.";
                return false;
            }

            if (point.Input is < 0 or > 255 || point.Output is < 0 or > 255)
            {
                error = "Curve inputs and outputs must be between 0 and 100%.";
                return false;
            }

            if (index == 0 && (point.Input != 0 || point.Output != 0))
            {
                error = "The first curve point must be 0% input and 0% output so a released key centres at zero.";
                return false;
            }

            if (index == points.Count - 1 && point.Input != 255)
            {
                error = "The last curve point must reach 100% input.";
                return false;
            }

            if (previous is not null)
            {
                if (point.Input <= previous.Input)
                {
                    error = "Curve inputs must increase strictly from 0% to 100%.";
                    return false;
                }

                if (point.Output < previous.Output)
                {
                    error = "Curve outputs cannot decrease.";
                    return false;
                }
            }

            previous = point;
        }

        error = null;
        return true;
    }

    private static double ApplyDeadZone(byte input, double deadZonePercent)
    {
        if (!double.IsFinite(deadZonePercent)) deadZonePercent = 0;
        var deadZone = Math.Clamp(deadZonePercent, 0, MaximumDeadZonePercent) / 100d;
        var raw = input / 255d;
        if (raw <= deadZone) return 0;
        if (deadZone <= 0) return Math.Clamp(raw, 0d, 1d);
        return Math.Clamp((raw - deadZone) / (1d - deadZone), 0d, 1d);
    }

    private static double EvaluatePoints(IReadOnlyList<RazerAnalogCurvePoint>? points, double x)
    {
        if (points is null || points.Count < 2) return x;
        if (x <= points[0].Input) return points[0].Output;
        for (var index = 1; index < points.Count; index++)
        {
            var right = points[index];
            var left = points[index - 1];
            if (x <= right.Input)
            {
                var span = right.Input - left.Input;
                if (span <= 0) return right.Output;
                var t = (x - left.Input) / span;
                return left.Output + (right.Output - left.Output) * t;
            }
        }

        return points[^1].Output;
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
}

/// <summary>
/// Stable byte codes for the host-only gamepad axis action. The code is stored in
/// the assignment data; curve/dead-zone parameters live in DeviceProfileSettings.Extras.
/// </summary>
public static class RazerKeypadGamepadActions
{
    public const int AxisOptionCount = 10;

    public static IReadOnlyList<string> AxisOptionKeys { get; } =
    [
        "RazerMappingGamepadRightTrigger",
        "RazerMappingGamepadLeftTrigger",
        "RazerMappingGamepadLeftStickXPositive",
        "RazerMappingGamepadLeftStickXNegative",
        "RazerMappingGamepadLeftStickYPositive",
        "RazerMappingGamepadLeftStickYNegative",
        "RazerMappingGamepadRightStickXPositive",
        "RazerMappingGamepadRightStickXNegative",
        "RazerMappingGamepadRightStickYPositive",
        "RazerMappingGamepadRightStickYNegative",
    ];

    public static IReadOnlyList<string> ButtonOptionKeys { get; } =
    [
        "RazerMappingGamepadA",
        "RazerMappingGamepadB",
        "RazerMappingGamepadX",
        "RazerMappingGamepadY",
        "RazerMappingGamepadLeftBumper",
        "RazerMappingGamepadRightBumper",
        "RazerMappingGamepadView",
        "RazerMappingGamepadMenu",
        "RazerMappingGamepadLeftStick",
        "RazerMappingGamepadRightStick",
        "RazerMappingGamepadDpadUp",
        "RazerMappingGamepadDpadDown",
        "RazerMappingGamepadDpadLeft",
        "RazerMappingGamepadDpadRight",
        "RazerMappingGamepadGuide",
    ];

    public static readonly RazerVirtualGamepadButton[] ButtonOptions =
    [
        RazerVirtualGamepadButton.A,
        RazerVirtualGamepadButton.B,
        RazerVirtualGamepadButton.X,
        RazerVirtualGamepadButton.Y,
        RazerVirtualGamepadButton.LeftBumper,
        RazerVirtualGamepadButton.RightBumper,
        RazerVirtualGamepadButton.View,
        RazerVirtualGamepadButton.Menu,
        RazerVirtualGamepadButton.LeftStick,
        RazerVirtualGamepadButton.RightStick,
        RazerVirtualGamepadButton.DpadUp,
        RazerVirtualGamepadButton.DpadDown,
        RazerVirtualGamepadButton.DpadLeft,
        RazerVirtualGamepadButton.DpadRight,
        RazerVirtualGamepadButton.Guide,
    ];

    private static readonly (RazerVirtualGamepadAxis Axis, RazerAnalogAxisDirection Direction)[] AxisOptions =
    [
        (RazerVirtualGamepadAxis.RightTrigger, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.LeftTrigger, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.LeftStickX, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.LeftStickX, RazerAnalogAxisDirection.Negative),
        (RazerVirtualGamepadAxis.LeftStickY, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.LeftStickY, RazerAnalogAxisDirection.Negative),
        (RazerVirtualGamepadAxis.RightStickX, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.RightStickX, RazerAnalogAxisDirection.Negative),
        (RazerVirtualGamepadAxis.RightStickY, RazerAnalogAxisDirection.Positive),
        (RazerVirtualGamepadAxis.RightStickY, RazerAnalogAxisDirection.Negative),
    ];

    public static bool TryDecodeAxisOption(
        int optionIndex,
        out RazerVirtualGamepadAxis axis,
        out RazerAnalogAxisDirection direction)
    {
        if (optionIndex is >= 0 and < AxisOptionCount)
        {
            (axis, direction) = AxisOptions[optionIndex];
            return true;
        }

        axis = default;
        direction = default;
        return false;
    }

    public static int AxisOptionIndex(
        RazerVirtualGamepadAxis axis,
        RazerAnalogAxisDirection direction)
    {
        for (var index = 0; index < AxisOptions.Length; index++)
        {
            if (AxisOptions[index].Axis == axis && AxisOptions[index].Direction == direction)
                return index;
        }

        return -1;
    }

    public static bool TryDecodeAxisAssignment(
        byte functionId,
        IReadOnlyList<byte>? data,
        out RazerVirtualGamepadAxis axis,
        out RazerAnalogAxisDirection direction,
        out int optionIndex)
    {
        axis = default;
        direction = default;
        optionIndex = -1;
        return functionId == RazerKeypadInputCatalog.HostGamepadAxisFunction &&
            data is { Count: 1 } &&
            TryDecodeAxisOption(data[0], out axis, out direction) &&
            (optionIndex = data[0]) >= 0;
    }

    public static int ButtonOptionIndex(RazerVirtualGamepadButton button)
    {
        for (var index = 0; index < ButtonOptions.Length; index++)
        {
            if (ButtonOptions[index] == button) return index;
        }

        return -1;
    }

    public static bool TryDecodeButtonAssignment(
        byte functionId,
        IReadOnlyList<byte>? data,
        out RazerVirtualGamepadButton button,
        out int optionIndex)
    {
        button = default;
        optionIndex = -1;
        if (functionId != RazerKeypadInputCatalog.HostGamepadButtonFunction ||
            data is not { Count: 1 } ||
            data[0] >= ButtonOptions.Length)
        {
            return false;
        }

        optionIndex = data[0];
        button = ButtonOptions[optionIndex];
        return true;
    }

    public static RazerHidButtonAssignment? CreateAssignment(RazerKeypadGamepadBinding binding)
    {
        if (binding.Axis is { } axis)
        {
            var option = AxisOptionIndex(axis, binding.Direction);
            return option < 0
                ? null
                : new RazerHidButtonAssignment(
                    binding.ButtonId,
                    binding.Mode,
                    RazerKeypadInputCatalog.HostGamepadAxisFunction,
                    [(byte)option]);
        }

        if (binding.Button is { } button)
        {
            var option = ButtonOptionIndex(button);
            return option < 0
                ? null
                : new RazerHidButtonAssignment(
                    binding.ButtonId,
                    binding.Mode,
                    RazerKeypadInputCatalog.HostGamepadButtonFunction,
                    [(byte)option]);
        }

        return null;
    }

    public static bool MatchesAssignment(
        RazerKeypadGamepadBinding binding,
        RazerHidButtonAssignment assignment)
    {
        if (binding.Axis is { } axis &&
            TryDecodeAxisAssignment(assignment.FunctionId, assignment.Data,
                out var assignmentAxis, out var direction, out _))
        {
            return assignmentAxis == axis && direction == binding.Direction;
        }

        if (binding.Button is { } button &&
            TryDecodeButtonAssignment(assignment.FunctionId, assignment.Data,
                out var assignmentButton, out _))
        {
            return assignmentButton == button;
        }

        return false;
    }

    public static RazerKeypadGamepadBinding FromAssignment(
        RazerHidButtonAssignment assignment,
        string keymapId)
    {
        if (TryDecodeAxisAssignment(assignment.FunctionId, assignment.Data,
                out var axis, out var direction, out _))
        {
            return new RazerKeypadGamepadBinding
            {
                KeymapId = keymapId,
                ButtonId = assignment.ButtonId,
                Mode = assignment.Mode,
                Axis = axis,
                Direction = direction,
                CurveMode = RazerAnalogCurveMode.Official,
                DeadZonePercent = 0,
                Points = RazerAnalogCurve.OfficialPoints.ToArray(),
            };
        }

        if (TryDecodeButtonAssignment(assignment.FunctionId, assignment.Data,
                out var button, out _))
        {
            return new RazerKeypadGamepadBinding
            {
                KeymapId = keymapId,
                ButtonId = assignment.ButtonId,
                Mode = assignment.Mode,
                Button = button,
            };
        }

        throw new InvalidDataException("The assignment is not a Tartarus Pro virtual gamepad action.");
    }
}

public sealed record RazerKeypadGamepadBinding
{
    public string KeymapId { get; init; } = "keymap-1";
    public byte ButtonId { get; init; }
    public byte Mode { get; init; }
    public RazerVirtualGamepadAxis? Axis { get; init; }
    public RazerAnalogAxisDirection Direction { get; init; } = RazerAnalogAxisDirection.Positive;
    public RazerVirtualGamepadButton? Button { get; init; }
    public RazerAnalogCurveMode CurveMode { get; init; } = RazerAnalogCurveMode.Official;
    public double DeadZonePercent { get; init; }
    public RazerAnalogCurvePoint[] Points { get; init; } = [];

    [JsonIgnore]
    public bool IsAxis => Axis.HasValue;

    public RazerKeypadGamepadBinding Copy() =>
        this with { Points = Points?.ToArray() ?? [] };

    public RazerHidButtonAssignment ToAssignment() =>
        RazerKeypadGamepadActions.CreateAssignment(this) ??
        throw new InvalidDataException("The virtual gamepad binding has no valid axis or button target.");
}

public sealed record RazerKeypadGamepadProfile
{
    public int Version { get; init; } = 1;
    public RazerKeypadGamepadBinding[] Bindings { get; init; } = [];

    public RazerKeypadGamepadProfile Copy() => new()
    {
        Version = Version,
        Bindings = (Bindings ?? []).Select(binding => binding?.Copy()!).ToArray(),
    };
}

public static class RazerKeypadGamepadProfiles
{
    public const string SettingKey = "tartaruspro.gamepad.v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static RazerKeypadGamepadProfile Decode(
        IReadOnlyDictionary<string, DeviceSettingValue>? extras)
    {
        if (extras is null ||
            !extras.TryGetValue(SettingKey, out var saved) ||
            saved is null ||
            string.IsNullOrWhiteSpace(saved.Value))
        {
            return new RazerKeypadGamepadProfile();
        }

        RazerKeypadGamepadProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<RazerKeypadGamepadProfile>(saved.Value, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The Tartarus Pro virtual gamepad profile is not valid JSON.", exception);
        }

        if (profile is null)
            throw new InvalidDataException("The Tartarus Pro virtual gamepad profile is empty.");
        Validate(profile);
        return profile.Copy();
    }

    public static DeviceSettingValue Encode(RazerKeypadGamepadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile);
        return new DeviceSettingValue
        {
            Kind = "json",
            Value = JsonSerializer.Serialize(profile, JsonOptions),
        };
    }

    public static void WriteToSettings(
        DeviceProfileSettings settings,
        RazerKeypadGamepadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Bindings.Length == 0)
        {
            settings.Extras.Remove(SettingKey);
            return;
        }

        settings.Extras[SettingKey] = Encode(profile);
    }

    public static RazerKeypadGamepadProfile FromKeymaps(
        IEnumerable<RazerKeypadKeymapDefinition>? keymaps)
    {
        if (keymaps is null) return new RazerKeypadGamepadProfile();
        var bindings = keymaps
            .Where(keymap => !string.IsNullOrWhiteSpace(keymap.Id))
            .SelectMany(keymap => (keymap.GamepadBindings ?? []).Select(binding =>
                binding.Copy() with { KeymapId = keymap.Id }))
            .ToArray();
        var profile = new RazerKeypadGamepadProfile { Bindings = bindings };
        Validate(profile);
        return profile;
    }

    public static void Validate(RazerKeypadGamepadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Version != 1)
            throw new InvalidDataException($"Unsupported Tartarus Pro virtual gamepad profile version {profile.Version}.");
        if (profile.Bindings is null)
            throw new InvalidDataException("The virtual gamepad profile has no binding list.");

        var keys = new HashSet<(string KeymapId, byte ButtonId, byte Mode)>();
        foreach (var binding in profile.Bindings)
        {
            ValidateBinding(binding);
            var key = (binding.KeymapId, binding.ButtonId, binding.Mode);
            if (!keys.Add(key))
            {
                throw new InvalidDataException(
                    $"The virtual gamepad profile repeats input 0x{binding.ButtonId:X2} layer {binding.Mode} " +
                    $"in keymap '{binding.KeymapId}'.");
            }
        }
    }

    public static void ValidateBinding(RazerKeypadGamepadBinding? binding)
    {
        if (binding is null)
            throw new InvalidDataException("A virtual gamepad binding cannot be null.");
        if (string.IsNullOrWhiteSpace(binding.KeymapId) || binding.KeymapId.Length > 64)
            throw new InvalidDataException("A virtual gamepad binding needs a valid keymap id.");
        if (binding.Mode > 1)
            throw new InvalidDataException("Only normal and HyperShift layers are supported.");
        if (binding.Axis.HasValue == binding.Button.HasValue)
            throw new InvalidDataException("A gamepad binding must select exactly one axis or button target.");
        if (!RazerKeypadInputCatalog.GetButtonIds(RazerKeypadInputCatalog.ProductId).Contains(binding.ButtonId))
            throw new InvalidDataException($"Unknown Tartarus Pro input 0x{binding.ButtonId:X2}.");

        if (binding.Axis is { } axis)
        {
            if (!Enum.IsDefined(axis))
                throw new InvalidDataException("Unknown virtual gamepad axis.");
            if (!RazerKeypadInputCatalog.IsAnalogButton(binding.ButtonId))
                throw new InvalidDataException("Only Tartarus Pro's twenty analog keys can drive a virtual gamepad axis.");
            if (axis is RazerVirtualGamepadAxis.LeftTrigger or RazerVirtualGamepadAxis.RightTrigger &&
                binding.Direction != RazerAnalogAxisDirection.Positive)
            {
                throw new InvalidDataException("Triggers only use the positive direction.");
            }

            if (!Enum.IsDefined(binding.CurveMode))
                throw new InvalidDataException("Unknown virtual gamepad curve mode.");
            if (!double.IsFinite(binding.DeadZonePercent) ||
                binding.DeadZonePercent is < 0 or > RazerAnalogCurve.MaximumDeadZonePercent)
            {
                throw new InvalidDataException(
                    $"Dead zone must be between 0 and {RazerAnalogCurve.MaximumDeadZonePercent:0}%.");
            }

            if (binding.Points is null)
                throw new InvalidDataException("The virtual gamepad curve point list cannot be null.");
            if (binding.CurveMode == RazerAnalogCurveMode.Custom &&
                !RazerAnalogCurve.TryValidatePoints(binding.Points, out var error))
            {
                throw new InvalidDataException(error ?? "The custom response curve is invalid.");
            }
            if (binding.CurveMode != RazerAnalogCurveMode.Custom &&
                binding.Points.Length > 0 &&
                !RazerAnalogCurve.TryValidatePoints(binding.Points, out var storedError))
            {
                throw new InvalidDataException(storedError ?? "The stored response curve is invalid.");
            }
        }
        else if (binding.Button is { } button)
        {
            if (!Enum.IsDefined(button))
                throw new InvalidDataException("Unknown virtual gamepad button.");
        }
    }

    public static string DescribeValue(RazerKeypadGamepadBinding binding)
    {
        if (binding.Axis is { } axis)
        {
            var direction = axis is RazerVirtualGamepadAxis.LeftTrigger or RazerVirtualGamepadAxis.RightTrigger
                ? string.Empty
                : binding.Direction == RazerAnalogAxisDirection.Positive ? "+" : "-";
            return FormattableString.Invariant($"{axis}{direction} {binding.CurveMode} dz={binding.DeadZonePercent:0.#}%");
        }

        return binding.Button?.ToString() ?? "?";
    }
}
