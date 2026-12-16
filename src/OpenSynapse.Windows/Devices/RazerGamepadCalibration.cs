using System.Diagnostics;
using System.Linq;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public enum RazerGamepadCalibrationPart
{
    LeftJoystick,
    RightJoystick,
    LeftTrigger,
    RightTrigger,
}

public enum RazerGamepadCalibrationWizardStep
{
    Idle,
    JoystickRight,
    JoystickDown,
    JoystickLeft,
    JoystickUp,
    JoystickRotate,
    TriggerPress,
    TriggerRelease,
    Complete,
    Error,
}

public sealed record RazerGamepadCalibrationLimits(
    int TriggerMax,
    int ValidationRange,
    ushort LeftTriggerPress,
    ushort LeftTriggerRelease,
    ushort RightTriggerPress,
    ushort RightTriggerRelease);

public sealed record RazerGamepadCalibrationBlock(
    RazerGamepadCalibrationPart Part,
    IReadOnlyList<ushort> Values);

public sealed record RazerGamepadCalibrationWriteResult(
    RazerGamepadCalibration Calibration,
    bool Changed);

public sealed class RazerGamepadCalibrationWriteException : InvalidOperationException
{
    public RazerGamepadCalibrationWriteException(
        string message,
        Exception innerException,
        bool recoverySucceeded,
        string? recoveryError,
        RazerGamepadCalibration? previousCalibration)
        : base(message, innerException)
    {
        RecoverySucceeded = recoverySucceeded;
        RecoveryError = recoveryError;
        PreviousCalibration = previousCalibration;
    }

    public bool RecoverySucceeded { get; }
    public string? RecoveryError { get; }
    public RazerGamepadCalibration? PreviousCalibration { get; }
}

/// <summary>
/// The calibration rules extracted from the Wolverine V4 middleware bundle (0A74/0A7C).
/// The alias wireless/TE identities resolve to those canonical bundles before matching.
/// </summary>
public static class RazerGamepadCalibrationRules
{
    public const int RangeMin = 0;
    public const int RangeMax = 8192;
    public const int IdealCenter = 4096;
    public const double DeadzoneRatio = 0.03;
    public const double AllowedDeviation = 0.09;
    public const double BoundaryTolerance = 0.12;
    public const double ValidityThreshold = 0.35;
    public const double CenterPointThreshold = 0.10;
    public const int TriggerMax = 2048;
    public const int TriggerValidationRange = 300;
    public const double TriggerPressValidity = 0.18;
    public const double TriggerReleaseValidity = 0.11;

    private static readonly RazerGamepadCalibrationLimits ProLimits = new(
        TriggerMax,
        TriggerValidationRange,
        LeftTriggerPress: 500,
        LeftTriggerRelease: 1490,
        RightTriggerPress: 600,
        RightTriggerRelease: 1600);

    private static readonly RazerGamepadCalibrationLimits TournamentEditionLimits = new(
        TriggerMax,
        TriggerValidationRange,
        LeftTriggerPress: 400,
        LeftTriggerRelease: 1400,
        RightTriggerPress: 500,
        RightTriggerRelease: 1500);

    public static bool Supports(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0A74 or 0x0A7C;

    public static RazerGamepadCalibrationLimits LimitsFor(ushort productId) =>
        RazerProductAliases.Canonical(productId) switch
        {
            0x0A74 => ProLimits,
            0x0A7C => TournamentEditionLimits,
            _ => throw new NotSupportedException(
                $"Product 0x{productId:X4} does not expose the Wolverine V4 calibration flow."),
        };

    public static RazerGamepadCalibrationControl ControlFor(RazerGamepadCalibrationPart part) => part switch
    {
        RazerGamepadCalibrationPart.LeftJoystick => RazerGamepadCalibrationControl.LeftJoystick,
        RazerGamepadCalibrationPart.RightJoystick => RazerGamepadCalibrationControl.RightJoystick,
        RazerGamepadCalibrationPart.LeftTrigger => RazerGamepadCalibrationControl.LeftTrigger,
        RazerGamepadCalibrationPart.RightTrigger => RazerGamepadCalibrationControl.RightTrigger,
        _ => throw new ArgumentOutOfRangeException(nameof(part)),
    };

    public static RazerGamepadCalibrationPart PartFor(RazerGamepadCalibrationControl control) => control switch
    {
        RazerGamepadCalibrationControl.LeftJoystick => RazerGamepadCalibrationPart.LeftJoystick,
        RazerGamepadCalibrationControl.RightJoystick => RazerGamepadCalibrationPart.RightJoystick,
        RazerGamepadCalibrationControl.LeftTrigger => RazerGamepadCalibrationPart.LeftTrigger,
        RazerGamepadCalibrationControl.RightTrigger => RazerGamepadCalibrationPart.RightTrigger,
        _ => throw new ArgumentOutOfRangeException(nameof(control)),
    };

    public static bool IsJoystick(RazerGamepadCalibrationPart part) =>
        part is RazerGamepadCalibrationPart.LeftJoystick or RazerGamepadCalibrationPart.RightJoystick;

    public static (int Offset, int Count) Slice(RazerGamepadCalibrationPart part) => part switch
    {
        RazerGamepadCalibrationPart.LeftJoystick => (0, 6),
        RazerGamepadCalibrationPart.RightJoystick => (6, 6),
        RazerGamepadCalibrationPart.LeftTrigger => (12, 2),
        RazerGamepadCalibrationPart.RightTrigger => (14, 2),
        _ => throw new ArgumentOutOfRangeException(nameof(part)),
    };

    public static ushort[] Extract(IReadOnlyList<ushort> values, RazerGamepadCalibrationPart part)
    {
        if (values.Count != 16)
        {
            throw new ArgumentException("Calibration must contain 16 values.", nameof(values));
        }

        var (offset, count) = Slice(part);
        var block = new ushort[count];
        for (var index = 0; index < count; index++)
        {
            block[index] = values[offset + index];
        }

        return block;
    }

    public static ushort[] Merge(
        IReadOnlyList<ushort> snapshot,
        RazerGamepadCalibrationPart part,
        IReadOnlyList<ushort> blockValues)
    {
        if (snapshot.Count != 16)
        {
            throw new ArgumentException("Calibration snapshot must contain 16 values.", nameof(snapshot));
        }

        var (offset, count) = Slice(part);
        if (blockValues.Count != count)
        {
            throw new ArgumentException(
                $"{part} calibration requires {count} values.", nameof(blockValues));
        }

        var merged = snapshot.ToArray();
        for (var index = 0; index < count; index++)
        {
            merged[offset + index] = blockValues[index];
        }

        return merged;
    }

    public static RazerGamepadCalibration ForControl(
        RazerGamepadCalibrationControl control,
        IReadOnlyList<ushort> values)
    {
        if (control is not (
            RazerGamepadCalibrationControl.LeftJoystick or
            RazerGamepadCalibrationControl.RightJoystick or
            RazerGamepadCalibrationControl.LeftTrigger or
            RazerGamepadCalibrationControl.RightTrigger))
        {
            throw new ArgumentOutOfRangeException(nameof(control));
        }

        if (values.Count != 16)
        {
            throw new ArgumentException("Calibration must contain 16 values.", nameof(values));
        }

        return new((byte)control, values.ToArray());
    }

    public static bool TryValidateBlock(
        ushort productId,
        RazerGamepadCalibrationPart part,
        IReadOnlyList<ushort> values,
        out string error)
    {
        error = string.Empty;
        if (!Supports(productId))
        {
            error = $"Product 0x{productId:X4} has no Wolverine V4 calibration rules.";
            return false;
        }

        var limits = LimitsFor(productId);
        var (_, count) = Slice(part);
        if (values.Count != count)
        {
            error = $"{part} calibration requires {count} values.";
            return false;
        }

        if (IsJoystick(part))
        {
            var centerX = values[0];
            var minX = values[1];
            var maxX = values[2];
            var centerY = values[3];
            var minY = values[4];
            var maxY = values[5];
            if (minX >= centerX || centerX >= maxX || minY >= centerY || centerY >= maxY ||
                maxX > RangeMax || maxY > RangeMax)
            {
                error = $"{part} must keep minimum < center < maximum within 0..{RangeMax}.";
                return false;
            }

            return true;
        }

        var triggerMin = values[0];
        var triggerMax = values[1];
        var (press, release) = part == RazerGamepadCalibrationPart.LeftTrigger
            ? (limits.LeftTriggerPress, limits.LeftTriggerRelease)
            : (limits.RightTriggerPress, limits.RightTriggerRelease);
        if (triggerMin <= RangeMin || triggerMax >= RangeMax ||
            triggerMin >= triggerMax ||
            triggerMin >= press ||
            triggerMax <= release ||
            triggerMax - triggerMin <= limits.ValidationRange)
        {
            error = $"{part} range {triggerMin}..{triggerMax} is outside the {part} validation limits " +
                $"(press < {press}, release > {release}, span > {limits.ValidationRange}).";
            return false;
        }

        return true;
    }

    public static void ValidateBlock(
        ushort productId,
        RazerGamepadCalibrationPart part,
        IReadOnlyList<ushort> values)
    {
        if (!TryValidateBlock(productId, part, values, out var error))
        {
            throw new InvalidDataException(error);
        }
    }

    public static void ValidateFull(ushort productId, IReadOnlyList<ushort> values)
    {
        if (values.Count != 16)
        {
            throw new InvalidDataException("Gamepad calibration must contain 16 values.");
        }

        foreach (var part in Enum.GetValues<RazerGamepadCalibrationPart>())
        {
            ValidateBlock(productId, part, Extract(values, part));
        }
    }

    public static ushort[] ComputeJoystickBlock(
        double centerX,
        double centerY,
        double rawMinX,
        double rawMaxX,
        double rawMinY,
        double rawMaxY)
    {
        var scale = 1 - BoundaryTolerance;
        // The middleware computes doubles and encodes them with JavaScript bitwise
        // shifts, which truncate toward zero. Keep the same encoding here.
        var calibratedMinX = centerX - (centerX - rawMinX) * scale;
        var calibratedMaxX = centerX + (rawMaxX - centerX) * scale;
        var calibratedMinY = centerY - (centerY - rawMinY) * scale;
        var calibratedMaxY = centerY + (rawMaxY - centerY) * scale;
        ushort Clamp(double value) => (ushort)Math.Clamp(value, RangeMin, RangeMax);

        return
        [
            Clamp(centerX),
            Clamp(calibratedMinX),
            Clamp(calibratedMaxX),
            Clamp(centerY),
            Clamp(calibratedMinY),
            Clamp(calibratedMaxY),
        ];
    }

    public static ushort[] ComputeTriggerBlock(double press, double release)
    {
        var lowerHeadroom = TriggerMax * 0.05 * 1;
        var upperHeadroom = TriggerMax * 0.02 * 1;
        var triggerMin = Math.Abs(Math.Floor(press - lowerHeadroom + 0.5));
        var triggerMax = Math.Abs(Math.Floor(release + upperHeadroom + 0.5));
        return
        [
            (ushort)Math.Clamp(triggerMin, 0, ushort.MaxValue),
            (ushort)Math.Clamp(triggerMax, 0, ushort.MaxValue),
        ];
    }
}

/// <summary>
/// Capture state machine for one calibration part. It only observes controller input;
/// hardware is written by the service after the caller accepts a complete result.
/// </summary>
public sealed class RazerGamepadCalibrationWizard
{
    private static readonly TimeSpan TriggerPressHold = TimeSpan.FromMilliseconds(2_000);
    private static readonly TimeSpan TriggerReleaseHold = TimeSpan.FromMilliseconds(3_000);
    private static readonly TimeSpan TriggerSampleInterval = TimeSpan.FromMilliseconds(10);
    private const int TriggerHoldSampleCount = 5;

    private readonly Func<TimeSpan> _clock;
    private readonly List<(double X, double Y)> _centerPoints = [];
    private readonly List<ushort> _triggerHoldSamples = [];
    private ushort _productId;
    private double _centerX;
    private double _centerY;
    private double _referenceX;
    private double _referenceY;
    private double _boundaryMinX;
    private double _boundaryMaxX;
    private double _boundaryMinY;
    private double _boundaryMaxY;
    private ushort _resting;
    private double _travelHeadroom;
    private bool _joystickDirectionReached;
    private ushort? _previousTriggerValue;
    private int _triggerStableCount;
    private bool _triggerHasTravelled;
    private bool _triggerHasReturned;
    private TimeSpan? _triggerHoldStartedAt;
    private TimeSpan _nextTriggerSampleAt;
    private ushort _pressValue;
    private RazerGamepadCalibrationBlock? _result;

    public RazerGamepadCalibrationWizard()
        : this(null)
    {
    }

    internal RazerGamepadCalibrationWizard(Func<TimeSpan>? clock)
    {
        var started = Stopwatch.GetTimestamp();
        _clock = clock ?? (() => Stopwatch.GetElapsedTime(started));
    }

    public RazerGamepadCalibrationPart? Part { get; private set; }
    public RazerGamepadCalibrationWizardStep Step { get; private set; } = RazerGamepadCalibrationWizardStep.Idle;
    public string Error { get; private set; } = string.Empty;
    public bool IsActive => Part is not null &&
        Step is not (RazerGamepadCalibrationWizardStep.Idle or
            RazerGamepadCalibrationWizardStep.Complete or
            RazerGamepadCalibrationWizardStep.Error);
    public bool IsComplete => Step == RazerGamepadCalibrationWizardStep.Complete && _result is not null;

    public void Start(
        ushort productId,
        RazerGamepadCalibrationPart part,
        RazerGamepadRawInput initialRaw)
    {
        Reset();
        if (!RazerGamepadCalibrationRules.Supports(productId))
        {
            throw new NotSupportedException(
                $"Product 0x{productId:X4} does not expose the Wolverine V4 calibration flow.");
        }

        _productId = productId;
        Part = part;
        if (RazerGamepadCalibrationRules.IsJoystick(part))
        {
            var (x, y) = GetStick(part, initialRaw);
            if (!IsValidStickInput(x) || !IsValidStickInput(y))
            {
                Fail("Initial stick position is outside the valid ADC range.");
                return;
            }

            var threshold = RazerGamepadCalibrationRules.RangeMax *
                RazerGamepadCalibrationRules.CenterPointThreshold;
            _referenceX = Math.Abs(x - RazerGamepadCalibrationRules.IdealCenter) > threshold
                ? RazerGamepadCalibrationRules.IdealCenter
                : x;
            _referenceY = Math.Abs(y - RazerGamepadCalibrationRules.IdealCenter) > threshold
                ? RazerGamepadCalibrationRules.IdealCenter
                : y;
            _centerX = _referenceX;
            _centerY = _referenceY;
            Step = RazerGamepadCalibrationWizardStep.JoystickRight;
            _joystickDirectionReached = false;
            return;
        }

        var initial = GetTrigger(part, initialRaw);
        _resting = initial <= RazerGamepadCalibrationRules.RangeMax ? initial : (ushort)RazerGamepadCalibrationRules.RangeMax;
        _travelHeadroom = _resting;
        Step = RazerGamepadCalibrationWizardStep.TriggerPress;
    }

    public void Observe(RazerGamepadRawInput raw)
    {
        if (!IsActive || Part is null)
        {
            throw new InvalidOperationException("The calibration wizard is not active.");
        }

        if (RazerGamepadCalibrationRules.IsJoystick(Part.Value))
        {
            ObserveJoystick(Part.Value, raw);
        }
        else
        {
            ObserveTrigger(Part.Value, raw, _clock());
        }
    }

    public bool TryGetCalibration(out RazerGamepadCalibrationBlock? calibration, out string error)
    {
        if (Step == RazerGamepadCalibrationWizardStep.Complete && _result is not null)
        {
            calibration = new(
                _result.Part,
                _result.Values.ToArray());
            error = string.Empty;
            return true;
        }

        calibration = null;
        error = Step == RazerGamepadCalibrationWizardStep.Error
            ? Error
            : "Calibration is not complete.";
        return false;
    }

    public void Cancel() => Reset();

    private void ObserveJoystick(RazerGamepadCalibrationPart part, RazerGamepadRawInput raw)
    {
        var (x, y) = GetStick(part, raw);
        if (!IsValidStickInput(x) || !IsValidStickInput(y))
        {
            Fail("Stick input is outside the valid ADC range.");
            return;
        }

        var range = RazerGamepadCalibrationRules.RangeMax;
        var centerTolerance = range * RazerGamepadCalibrationRules.CenterPointThreshold;
        var activityThreshold = range * RazerGamepadCalibrationRules.ValidityThreshold;
        switch (Step)
        {
            case RazerGamepadCalibrationWizardStep.JoystickRight:
                if (!_joystickDirectionReached && x > range - activityThreshold)
                {
                    _joystickDirectionReached = true;
                    return;
                }

                if (_joystickDirectionReached && IsWithinReferenceCenter(x, y, centerTolerance))
                {
                    AdvanceJoystickStep(RazerGamepadCalibrationWizardStep.JoystickDown, x, y);
                }
                return;

            case RazerGamepadCalibrationWizardStep.JoystickDown:
                if (!_joystickDirectionReached && y < activityThreshold)
                {
                    _joystickDirectionReached = true;
                    return;
                }

                if (_joystickDirectionReached && IsWithinReferenceCenter(x, y, centerTolerance))
                {
                    AdvanceJoystickStep(RazerGamepadCalibrationWizardStep.JoystickLeft, x, y);
                }
                return;

            case RazerGamepadCalibrationWizardStep.JoystickLeft:
                if (!_joystickDirectionReached && x < activityThreshold)
                {
                    _joystickDirectionReached = true;
                    return;
                }

                if (_joystickDirectionReached && IsWithinReferenceCenter(x, y, centerTolerance))
                {
                    AdvanceJoystickStep(RazerGamepadCalibrationWizardStep.JoystickUp, x, y);
                }
                return;

            case RazerGamepadCalibrationWizardStep.JoystickUp:
                if (!_joystickDirectionReached && y > range - activityThreshold)
                {
                    _joystickDirectionReached = true;
                    return;
                }

                if (_joystickDirectionReached && IsWithinReferenceCenter(x, y, centerTolerance))
                {
                    AdvanceJoystickStep(RazerGamepadCalibrationWizardStep.JoystickRotate, x, y);
                }
                return;

            case RazerGamepadCalibrationWizardStep.JoystickRotate:
                _boundaryMinX = Math.Min(_boundaryMinX, x);
                _boundaryMaxX = Math.Max(_boundaryMaxX, x);
                _boundaryMinY = Math.Min(_boundaryMinY, y);
                _boundaryMaxY = Math.Max(_boundaryMaxY, y);
                if (_boundaryMinX < activityThreshold &&
                    _boundaryMaxX > range - activityThreshold &&
                    _boundaryMinY < activityThreshold &&
                    _boundaryMaxY > range - activityThreshold)
                {
                    CompleteJoystick(part);
                }
                return;
        }
    }

    private void AdvanceJoystickStep(
        RazerGamepadCalibrationWizardStep next,
        double centerSampleX,
        double centerSampleY)
    {
        // The vendor V3 handler records one resting-center reading after each
        // directional move and averages those four readings for the final center.
        _centerPoints.Add((centerSampleX, centerSampleY));
        if (next == RazerGamepadCalibrationWizardStep.JoystickRotate)
        {
            var averageX = _centerPoints.Average(point => point.X);
            var averageY = _centerPoints.Average(point => point.Y);
            var deadzone = RazerGamepadCalibrationRules.IdealCenter *
                RazerGamepadCalibrationRules.DeadzoneRatio;
            if (_centerPoints.Count != 4 ||
                _centerPoints.Any(point =>
                    Math.Abs(point.X - averageX) > deadzone ||
                    Math.Abs(point.Y - averageY) > deadzone))
            {
                Fail("Center samples are too far apart; keep the stick still and retry.");
                return;
            }

            _centerX = averageX;
            _centerY = averageY;
            _boundaryMinX = _boundaryMaxX = _centerX;
            _boundaryMinY = _boundaryMaxY = _centerY;
        }

        Step = next;
        _joystickDirectionReached = false;
    }

    private void CompleteJoystick(RazerGamepadCalibrationPart part)
    {
        var block = RazerGamepadCalibrationRules.ComputeJoystickBlock(
            _centerX, _centerY, _boundaryMinX, _boundaryMaxX, _boundaryMinY, _boundaryMaxY);
        if (!RazerGamepadCalibrationRules.TryValidateBlock(
                _productId, part, block, out var error))
        {
            Fail(error);
            return;
        }

        _result = new(part, block);
        Step = RazerGamepadCalibrationWizardStep.Complete;
        Error = string.Empty;
    }

    private void ObserveTrigger(
        RazerGamepadCalibrationPart part,
        RazerGamepadRawInput raw,
        TimeSpan timestamp)
    {
        var value = GetTrigger(part, raw);
        if (value > RazerGamepadCalibrationRules.RangeMax)
        {
            Fail("Trigger input is outside the valid ADC range.");
            return;
        }

        if (_triggerHoldSamples.Count > 0)
        {
            if (timestamp < _nextTriggerSampleAt)
            {
                return;
            }

            _triggerHoldSamples.Add(value);
            _nextTriggerSampleAt = timestamp + TriggerSampleInterval;
            if (_triggerHoldSamples.Count < TriggerHoldSampleCount)
            {
                return;
            }

            var sampled = (ushort)Math.Clamp(
                Math.Floor(_triggerHoldSamples.Average(sample => (double)sample) + 0.5),
                RazerGamepadCalibrationRules.RangeMin,
                RazerGamepadCalibrationRules.RangeMax);
            if (Step == RazerGamepadCalibrationWizardStep.TriggerPress)
            {
                _pressValue = sampled;
                Step = RazerGamepadCalibrationWizardStep.TriggerRelease;
                ResetTriggerState();
                return;
            }

            var block = RazerGamepadCalibrationRules.ComputeTriggerBlock(_pressValue, sampled);
            if (!RazerGamepadCalibrationRules.TryValidateBlock(
                    _productId, part, block, out var error))
            {
                Fail(error);
                return;
            }

            _result = new(part, block);
            Step = RazerGamepadCalibrationWizardStep.Complete;
            Error = string.Empty;
            return;
        }

        var stabilityTolerance = _travelHeadroom * 0.01;
        if (_previousTriggerValue is { } last &&
            Math.Abs(value - last) <= stabilityTolerance)
        {
            _triggerStableCount++;
        }
        else
        {
            _triggerStableCount = 0;
        }

        _previousTriggerValue = value;
        var valid = false;
        if (Step == RazerGamepadCalibrationWizardStep.TriggerPress)
        {
            var pressThreshold = RazerGamepadCalibrationRules.TriggerMax *
                RazerGamepadCalibrationRules.TriggerPressValidity;
            _triggerHasTravelled |= value <= pressThreshold;
            valid = _triggerHasTravelled &&
                value <= pressThreshold &&
                _triggerStableCount >= 5;
        }
        else if (Step == RazerGamepadCalibrationWizardStep.TriggerRelease)
        {
            var releaseThreshold = _resting - Math.Min(
                _travelHeadroom * 0.01,
                RazerGamepadCalibrationRules.TriggerMax *
                    RazerGamepadCalibrationRules.TriggerReleaseValidity);
            _triggerHasReturned |= value >= releaseThreshold;
            valid = _triggerHasReturned &&
                value >= releaseThreshold &&
                _triggerStableCount >= 5;
        }

        if (!valid)
        {
            _triggerHoldStartedAt = null;
            return;
        }

        _triggerHoldStartedAt ??= timestamp;
        var hold = Step == RazerGamepadCalibrationWizardStep.TriggerPress
            ? TriggerPressHold
            : TriggerReleaseHold;
        if (timestamp - _triggerHoldStartedAt.Value < hold)
        {
            return;
        }

        _triggerHoldSamples.Add(value);
        _nextTriggerSampleAt = timestamp + TriggerSampleInterval;
    }

    private void ResetTriggerState()
    {
        _previousTriggerValue = null;
        _triggerStableCount = 0;
        _triggerHasTravelled = false;
        _triggerHasReturned = false;
        _triggerHoldStartedAt = null;
        _triggerHoldSamples.Clear();
        _nextTriggerSampleAt = default;
    }

    private void Fail(string error)
    {
        Error = error;
        Step = RazerGamepadCalibrationWizardStep.Error;
        _result = null;
    }

    private void Reset()
    {
        Part = null;
        Step = RazerGamepadCalibrationWizardStep.Idle;
        Error = string.Empty;
        _productId = 0;
        _centerPoints.Clear();
        _joystickDirectionReached = false;
        ResetTriggerState();
        _centerX = _centerY = 0;
        _referenceX = _referenceY = 0;
        _boundaryMinX = _boundaryMaxX = _boundaryMinY = _boundaryMaxY = 0;
        _resting = 0;
        _travelHeadroom = 0;
        _pressValue = 0;
        _result = null;
    }

    private static (double X, double Y) GetStick(
        RazerGamepadCalibrationPart part,
        RazerGamepadRawInput raw) => part switch
        {
            RazerGamepadCalibrationPart.LeftJoystick => (raw.LeftX, raw.LeftY),
            RazerGamepadCalibrationPart.RightJoystick => (raw.RightX, raw.RightY),
            _ => throw new ArgumentOutOfRangeException(nameof(part)),
        };

    private static ushort GetTrigger(
        RazerGamepadCalibrationPart part,
        RazerGamepadRawInput raw) => part switch
        {
            RazerGamepadCalibrationPart.LeftTrigger => raw.LeftTrigger,
            RazerGamepadCalibrationPart.RightTrigger => raw.RightTrigger,
            _ => throw new ArgumentOutOfRangeException(nameof(part)),
        };

    private static bool IsValidStickInput(double value) =>
        value > RazerGamepadCalibrationRules.RangeMin &&
        value < RazerGamepadCalibrationRules.RangeMax;

    private bool IsWithinReferenceCenter(double x, double y, double centerTolerance) =>
        Math.Abs(x - _referenceX) <= centerTolerance &&
        Math.Abs(y - _referenceY) <= centerTolerance;
}
