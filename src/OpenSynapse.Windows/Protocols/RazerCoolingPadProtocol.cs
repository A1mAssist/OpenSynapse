namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// 0F43 selects generic rzDevice25. In its 6259.9704435af82c7937e70b chunk,
/// modules 63472/91655 declare 0D:01/81 as [class, fan, speed] and use data[2].
/// Module 74967 divides the curve and HyperBoost targets by 50 before sending.
/// The 50 RPM scale applies to the target only. The generic 0D:88 getter
/// returns one byte with no confirmed conversion for the pad.
/// </summary>
public static partial class RazerCoolingPadProtocol
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductId = 0x0F43;

    /// <summary>Thermal class used by the generic rzDevice25 fan API.</summary>
    public const byte ClassId = 0x01;

    /// <summary>Thermal id for Fan1.</summary>
    public const byte ThermalId = 0x05;

    /// <summary>
    /// Lowest running target in the pad's smart-curve tables.
    /// </summary>
    public const int MinimumRpm = 500;

    /// <summary>
    /// Highest speed the bundle writes for curves and the separate manual target.
    /// Fixed presets use their own per-mode ranges; see <see cref="FixedPresetRange"/>.
    /// </summary>
    public const int MaximumRpm = 2700;

    /// <summary>Highest speed accepted by the High fixed preset.</summary>
    public const int MaximumFixedPresetRpm = 3200;

    /// <summary>Both speed and cooling-mode commands carry one byte in 50 RPM steps.</summary>
    public const int RpmPerUnit = 50;
    public const int RpmStep = RpmPerUnit;

    private const byte TransactionId = 0x1F;
    private const byte CommandClass = 0x0D;
    private const byte SetSpeedCommandId = 0x01;
    private const byte GetSpeedCommandId = 0x81;
    private const byte GetCurrentSpeedCommandId = 0x88;
    private const byte GetFanInformationCommandId = 0x83;
    private const byte SetCoolingModeCommandId = 0x10;
    private const byte GetCoolingModeCommandId = 0x90;
    /// <summary>0D:90/0D:10 owner for the firmware-owned preset record.</summary>
    public const byte CoolingModeOwnerFirmware = 0x00;
    /// <summary>0D:90/0D:10 owner for the Synapse/OpenSynapse preset record.</summary>
    public const byte CoolingModeOwnerSynapse = 0x01;
    private const byte SpeedDataSize = 0x03;
    private const byte GetFanInformationDataSize = 0x0C;
    private const byte CoolingModeDataSize = 0x03;

    public static byte[] CreateGetSpeedRequest() =>
        RazerFeatureReport.CreateRequest(
            TransactionId,
            SpeedDataSize,
            CommandClass,
            GetSpeedCommandId,
            new[] { ClassId, ThermalId });

    internal static byte[] CreateGetCurrentSpeedRequest() =>
        RazerFeatureReport.CreateRequest(
            TransactionId, SpeedDataSize, CommandClass, GetCurrentSpeedCommandId, [ClassId, ThermalId]);

    public static byte[] CreateSetSpeedRequest(int rpm) =>
        RazerFeatureReport.CreateRequest(
            TransactionId,
            SpeedDataSize,
            CommandClass,
            SetSpeedCommandId,
            new[] { ClassId, ThermalId, (byte)ToUnits(rpm) });

    /// <summary>
    /// Verifies the 0D:01 write acknowledgement. Its payload echoes the thermal
    /// object and requested 50-RPM units. 0D:81 instead reports the fan ramping
    /// toward that target, so it is not an immediate write acknowledgement.
    /// </summary>
    public static int ParseTargetWriteEcho(ReadOnlySpan<byte> response, int expectedRpm)
    {
        var request = CreateSetSpeedRequest(expectedRpm);
        ValidateResponse(response, request);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != ClassId || arguments[1] != ThermalId ||
            arguments[2] != ToUnits(expectedRpm))
        {
            throw new InvalidOperationException(
                $"Cooling pad target echo mismatch: expected {expectedRpm} RPM, " +
                $"got class={arguments[0]}, thermal={arguments[1]}, units={arguments[2]}.");
        }

        return arguments[2] * RpmPerUnit;
    }

    public static byte[] CreateSetCurveSpeedRequest(int rpm) =>
        CreateSetSpeedRequest(QuantizeTargetRpm(rpm));

    public static byte[] CreateGetFanInformationRequest() =>
        RazerFeatureReport.CreateRequest(
            TransactionId,
            GetFanInformationDataSize,
            CommandClass,
            GetFanInformationCommandId,
            new[] { ClassId });

    /// <summary>
    /// Reads one owner's last 0D:10 selection. Owner 0 is firmware-owned; owner 1
    /// is the Synapse/OpenSynapse record.
    /// </summary>
    public static byte[] CreateGetCoolingModeRequest(byte source = CoolingModeOwnerSynapse)
    {
        if (source > CoolingModeOwnerSynapse)
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "Cooling mode owner must be 0 or 1.");
        }

        return RazerFeatureReport.CreateRequest(
            TransactionId,
            CoolingModeDataSize,
            CommandClass,
            GetCoolingModeCommandId,
            new[] { source, (byte)0, (byte)0 });
    }

    /// <summary>
    /// Selects one of the three fan-speed presets. Owner 1 is Synapse/OpenSynapse;
    /// the pad stores the preset's speed as 50-RPM units in the shared preset table.
    /// </summary>
    public static byte[] CreateSetCoolingModeRequest(RazerCoolingPadFixedMode mode)
        => CreateSetFixedModeRequest(mode, RpmFor(mode));

    internal static byte OwnerFor(RazerCoolingPadFixedMode mode) =>
        mode == RazerCoolingPadFixedMode.Off ? CoolingModeOwnerFirmware : CoolingModeOwnerSynapse;

    public static byte[] CreateSetFixedModeRequest(RazerCoolingPadFixedMode mode, int rpm)
    {
        return CreateSetCoolingModeRequest(
            (byte)mode,
            OwnerFor(mode),
            UnitsFor(mode, rpm));
    }

    /// <summary>Selects one of the bundle's smart-curve modes without a target speed.</summary>
    public static byte[] CreateSetSmartModeRequest(RazerCoolingPadSmartMode mode) =>
        CreateSetCoolingModeRequest((byte)mode, CoolingModeOwnerFirmware, 0);

    public static byte[] CreateSetCoolingModeRequest(byte mode, byte source, byte units)
    {
        if (mode > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Cooling mode must be 0..6.");
        }
        if (source > CoolingModeOwnerSynapse)
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "Cooling mode source must be 0 or 1.");
        }
        if (source == CoolingModeOwnerSynapse && mode > 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode), mode, "The Synapse owner accepts only the Low, Mid and High presets.");
        }
        if (!IsValidSpeed(units) || (mode > 2 && units * RpmPerUnit > MaximumRpm))
        {
            throw new ArgumentOutOfRangeException(nameof(units), units, "Invalid cooling pad speed units.");
        }
        if (mode <= 2)
        {
            var range = FixedPresetRange((RazerCoolingPadFixedMode)mode);
            var rpm = units * RpmPerUnit;
            if (rpm < range.MinimumRpm || rpm > range.MaximumRpm)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(units),
                    units,
                    $"Cooling pad mode {mode} accepts {range.MinimumRpm}..{range.MaximumRpm} RPM.");
            }
        }

        return RazerFeatureReport.CreateRequest(
            TransactionId,
            CoolingModeDataSize,
            CommandClass,
            SetCoolingModeCommandId,
            new[] { source, mode, units });
    }

    public static RazerCoolingPadFixedPresetRange FixedPresetRange(RazerCoolingPadFixedMode mode) => mode switch
    {
        RazerCoolingPadFixedMode.Low => new(500, 2000, 1600),
        RazerCoolingPadFixedMode.Mid => new(1500, 2500, 2200),
        RazerCoolingPadFixedMode.High => new(1900, 3200, 2700),
        RazerCoolingPadFixedMode.Off => new(0, 0, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public static int RpmFor(RazerCoolingPadFixedMode mode) => FixedPresetRange(mode).DefaultRpm;

    public static byte UnitsFor(RazerCoolingPadFixedMode mode) => (byte)(RpmFor(mode) / RpmPerUnit);

    public static byte UnitsFor(RazerCoolingPadFixedMode mode, int rpm) =>
        (byte)(NormalizeFixedPresetRpm(mode, rpm) / RpmPerUnit);

    public static int NormalizeFixedPresetRpm(RazerCoolingPadFixedMode mode, int rpm)
    {
        var range = FixedPresetRange(mode);
        var clamped = Math.Clamp(rpm, range.MinimumRpm, range.MaximumRpm);
        return (int)Math.Round(
            clamped / (double)RpmPerUnit,
            MidpointRounding.AwayFromZero) * RpmPerUnit;
    }

    /// <summary>
    /// Reads a 0D:90 reply for the requested owner. Fixed presets answer with
    /// [owner, preset, 50-RPM units]; the firmware's other presets answer with
    /// only [owner, preset], so 0D:90 does not always echo the request size.
    /// </summary>
    public static RazerCoolingPadCoolingMode ParseCoolingMode(
        ReadOnlySpan<byte> response,
        byte source = CoolingModeOwnerSynapse)
    {
        var request = CreateGetCoolingModeRequest(source);
        if (!RazerFeatureReport.MatchesCommand(request, response) ||
            response[0] != request[0] || response[1] != 0x02)
        {
            throw new InvalidOperationException(
                "Cooling pad returned an invalid or out-of-order 0D:90 feature report.");
        }

        var responseSize = response[RazerFeatureReport.DataSizeOffset];
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if ((responseSize is not (2 or 3)) || arguments[0] != source || arguments[1] > 6 ||
            (arguments[1] <= 2 && (responseSize != 3 || arguments[2] == 0 || !IsValidSpeed(arguments[2]))))
        {
            throw new InvalidOperationException(
                $"Invalid cooling pad mode reply: owner={arguments[0]}, mode={arguments[1]}, " +
                $"units={arguments[2]}, size={responseSize}.");
        }

        var units = responseSize == 3 ? arguments[2] : (byte)0;
        return new RazerCoolingPadCoolingMode(
            arguments[0],
            arguments[1],
            units,
            units * RpmPerUnit);
    }

    private static byte ReadFan1Byte(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        ValidateResponse(response, request);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != ClassId || arguments[1] != ThermalId)
        {
            throw new InvalidOperationException(
                "Cooling pad returned an unexpected thermal object; expected class 1, Fan1 (thermal id 5).");
        }

        return arguments[2];
    }

    internal static byte ParseCurrentSpeedRaw(ReadOnlySpan<byte> response) =>
        ReadFan1Byte(response, CreateGetCurrentSpeedRequest());

    /// <summary>Reads the Fan1 target. Zero is a valid target, independent of rotor speed.</summary>
    public static int ParseTargetRpm(ReadOnlySpan<byte> response)
    {
        var units = ReadFan1Byte(response, CreateGetSpeedRequest());
        if (!IsValidSpeed(units))
        {
            throw new InvalidOperationException($"Invalid cooling pad target: {units} units.");
        }

        return units * RpmPerUnit;
    }

    /// <summary>Compatibility entry point for the 0D:81 target readback.</summary>
    public static int ParseSpeedRpm(ReadOnlySpan<byte> response) => ParseTargetRpm(response);

    /// <summary>
    /// Reads the fan-curve fields: thermal sampling, hysteresis, fan update
    /// interval, and maximum delta. The three pairs are big-endian 16-bit values.
    /// </summary>
    public static RazerCoolingPadFanInformation ParseFanInformation(ReadOnlySpan<byte> response)
    {
        ValidateResponse(response, CreateGetFanInformationRequest());
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != ClassId)
        {
            throw new InvalidOperationException("Cooling pad returned an unexpected thermal class.");
        }

        return new RazerCoolingPadFanInformation(
            ReadBigEndianUInt16(arguments, 1),
            arguments[3],
            ReadBigEndianUInt16(arguments, 4),
            ReadBigEndianUInt16(arguments, 6));
    }

    /// <summary>Matches Math.floor(rpm / FACTOR) for curves and older saved targets.</summary>
    public static int QuantizeTargetRpm(int rpm)
    {
        if (rpm is < MinimumRpm or > MaximumRpm)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rpm), rpm, $"Cooling pad speed must be {MinimumRpm}..{MaximumRpm} RPM.");
        }

        return rpm / RpmPerUnit * RpmPerUnit;
    }

    /// <summary>Manual writes must specify an exactly representable running target.</summary>
    public static int ToUnits(int rpm)
    {
        if (QuantizeTargetRpm(rpm) != rpm)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rpm),
                rpm,
                $"Cooling pad speed must be a multiple of {RpmPerUnit} RPM.");
        }

        return rpm / RpmPerUnit;
    }

    private static bool IsValidSpeed(byte units) =>
        units == 0 || units * RpmPerUnit is >= MinimumRpm and <= MaximumFixedPresetRpm;

    private static int ReadBigEndianUInt16(ReadOnlySpan<byte> source, int offset) =>
        (source[offset] << 8) | source[offset + 1];

    private static void ValidateResponse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        // The transport matches the rolling transaction id against the request it sent.
        if (!RazerFeatureReport.MatchesCommand(request, response) ||
            response[0] != request[0] || response[1] != 0x02 || response[6] != request[6])
        {
            throw new InvalidOperationException(
                $"Cooling pad returned an invalid or out-of-order 0D:{request[8]:X2} feature report.");
        }
    }
}

/// <summary>Three physical gears. Off is a firmware command for legacy profiles, not a fourth gear.</summary>
public enum RazerCoolingPadFixedMode : byte
{
    Low = 0,
    Mid = 1,
    High = 2,
    Off = 6,
}

/// <summary>The allowed target window for one fixed preset, in 50-RPM steps.</summary>
public readonly record struct RazerCoolingPadFixedPresetRange(
    int MinimumRpm,
    int MaximumRpm,
    int DefaultRpm);

/// <summary>Smart-curve modes the 0F43 bundle selects with 0D:10 source 0.</summary>
public enum RazerCoolingPadSmartMode : byte
{
    Quiet = 3,
    Balanced = 4,
    Performance = 5,
}

/// <summary>One owner's 0D:90 record; ModeId may also carry quiet/balanced/performance/off.</summary>
public readonly record struct RazerCoolingPadCoolingMode(
    byte Source,
    byte ModeId,
    byte SpeedUnits,
    int Rpm);

/// <summary>Fan-curve description the cooling pad reports for its thermal fan.</summary>
public readonly record struct RazerCoolingPadFanInformation(
    int ThermalSamplingInterval,
    byte Hysteresis,
    int FanUpdateInterval,
    int FanMaximumDelta);
