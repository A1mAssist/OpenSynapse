using System.Text;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Battery levels reported by the AudioAWKittyBLE family. Headset models return one
/// level; earbud models return right and left separately.
/// </summary>
public readonly record struct RazerAwBatteryState(
    byte? HeadsetPercent,
    byte? RightEarbudPercent,
    byte? LeftEarbudPercent);

public enum RazerAwHeadsetConnectionStatus : byte
{
    NoConnection = 0,
    BleConnected = 1,
    DongleConnected = 2,
}

public enum RazerAwEarbudConnectionStatus : byte
{
    ConnectedAsMaster = 0,
    ConnectedAsSlave = 1,
    NoConnection = 2,
}

public enum RazerAwChargingStatus : byte
{
    NotCharging = 0,
    Charging = 1,
    ChargingFailed = 2,
}

public enum RazerAwChromaEffect : byte
{
    Off = 0,
    Spectrum = 1,
    Breathing = 2,
    Static = 3,
    AudioMeter = 4,
    Streaming = 5,
    On = 255,
}

public readonly record struct RazerAwChromaState(
    RazerAwChromaEffect Effect,
    byte[] PrimaryColor,
    byte[] SecondaryColor);

public readonly record struct RazerAwConnectionState(
    RazerAwHeadsetConnectionStatus? Headset,
    RazerAwEarbudConnectionStatus? Right,
    RazerAwEarbudConnectionStatus? Left);

public readonly record struct RazerAwFirmwareVersion(
    byte Major,
    byte Minor,
    byte Internal,
    byte Reserved)
{
    public override string ToString() => $"{Major}.{Minor}.{Internal}.{Reserved}";
}

/// <summary>
/// Razer audio BLE protocol used by the AudioAWKittyBLE family (0309 / 0530 / 0534 /
/// 0562 / 057E / 057F). Frames have a 3-byte header [command, transferType, payloadLength]
/// followed by the payload. Replies use transfer type 0x01 or 0x02 on the notify
/// characteristic. Reads omit the payload; writes carry the requested control values.
/// </summary>
public static class RazerAwBleProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-aw-ble")
        .Object("frame", "commands", "gatt", "payload");
    private static readonly PackJson Frame = Definition["frame"].Object("headerLength", "command", "transfer", "length", "requestType", "replyTypes");
    private static readonly PackJson Gatt = Definition["gatt"].Object(nameof(ServiceUuid), nameof(WriteCharacteristicUuid), nameof(NotifyCharacteristicUuid));
    private static readonly PackJson Commands = Definition["commands"].Object(
        nameof(SerialGetCommand), nameof(FirmwareGetCommand), nameof(VolumeGetCommand), nameof(VolumeSetCommand),
        nameof(SidetoneGetCommand), nameof(SidetoneSetCommand), nameof(GameModeGetCommand), nameof(GameModeSetCommand),
        nameof(EqPresetGetCommand), nameof(EqPresetSetCommand), nameof(AutoPowerOffGetCommand), nameof(AutoPowerOffSetCommand),
        nameof(DndGetCommand), nameof(DndSetCommand), nameof(ChromaEffectGetCommand), nameof(ChromaEffectSetCommand),
        nameof(ChromaBrightnessGetCommand), nameof(ChromaBrightnessSetCommand), nameof(ChromaBreathingColorGetCommand), nameof(ChromaBreathingColorSetCommand),
        nameof(ChromaStaticColorGetCommand), nameof(ChromaStaticColorSetCommand), nameof(ChromaAudioMeterColorGetCommand), nameof(ChromaAudioMeterColorSetCommand),
        nameof(BassGetCommand), nameof(BassSetCommand), nameof(HapticsGetCommand), nameof(HapticsSetCommand),
        nameof(MicEqPresetGetCommand), nameof(MicEqPresetSetCommand), nameof(MicCustomEqBandsGetCommand), nameof(MicCustomEqBandsSetCommand),
        nameof(ConnectionGetCommand), nameof(ChargingGetCommand), nameof(CustomEqBandsGetCommand), nameof(CustomEqBandsSetCommand),
        nameof(BatteryCommand));
    private static readonly PackJson Payload = Definition["payload"].Object(
        "value", "headset", "right", "left", "firmware", "eqBandCount",
        "eqBias", "sidetoneMaximum", "autoPowerOffMinutes");
    private static byte Command(string name) => Commands[name].Byte();
    public static readonly int CustomEqBandCount = Payload["eqBandCount"].Integer(1, 255);
    private static readonly int EqBias = Payload["eqBias"].Integer(1, 63);
    private static readonly int SidetoneMaximum = Payload["sidetoneMaximum"].Integer(1, 255);
    private static readonly int ValueOffset = Payload["value"].Byte();
    private static readonly int HeadsetOffset = Payload["headset"].Byte();
    private static readonly int RightOffset = Payload["right"].Byte();
    private static readonly int LeftOffset = Payload["left"].Byte();
    private static readonly int[] FirmwareOffsets = Payload["firmware"].Array(4, 4).Select(x => (int)x.Byte()).ToArray();
    public static readonly int[] CustomEqFrequencies =
        [31, 63, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000];
    public static readonly int[] MicCustomEqFrequencies =
        [250, 750, 1_000, 1_200, 1_500, 2_300, 3_000, 4_000, 5_000, 7_000];
    public const int HapticsMinLevel = 0;
    public const int HapticsMaxLevel = 6;

    public static readonly Guid ServiceUuid = Guid.Parse(Gatt[nameof(ServiceUuid)].Text());
    public static readonly Guid WriteCharacteristicUuid = Guid.Parse(Gatt[nameof(WriteCharacteristicUuid)].Text());
    public static readonly Guid NotifyCharacteristicUuid = Guid.Parse(Gatt[nameof(NotifyCharacteristicUuid)].Text());

    public static readonly byte SerialGetCommand = Command(nameof(SerialGetCommand));
    public static readonly byte FirmwareGetCommand = Command(nameof(FirmwareGetCommand));
    public static readonly byte VolumeGetCommand = Command(nameof(VolumeGetCommand));
    public static readonly byte VolumeSetCommand = Command(nameof(VolumeSetCommand));
    public static readonly byte SidetoneGetCommand = Command(nameof(SidetoneGetCommand));
    public static readonly byte SidetoneSetCommand = Command(nameof(SidetoneSetCommand));
    public static readonly byte GameModeGetCommand = Command(nameof(GameModeGetCommand));
    public static readonly byte GameModeSetCommand = Command(nameof(GameModeSetCommand));
    public static readonly byte EqPresetGetCommand = Command(nameof(EqPresetGetCommand));
    public static readonly byte EqPresetSetCommand = Command(nameof(EqPresetSetCommand));
    // The six AW BLE headsets run the AudioAWBLE override, which stores an index
    // into AutoPowerOffMinuteOptions in 0x2C/0xAC. The neighboring 0x27/0xA7
    // pair is the DND switch.
    public static readonly byte AutoPowerOffGetCommand = Command(nameof(AutoPowerOffGetCommand));
    public static readonly byte AutoPowerOffSetCommand = Command(nameof(AutoPowerOffSetCommand));
    public static readonly byte DndGetCommand = Command(nameof(DndGetCommand));
    public static readonly byte DndSetCommand = Command(nameof(DndSetCommand));
    public static readonly byte ChromaEffectGetCommand = Command(nameof(ChromaEffectGetCommand));
    public static readonly byte ChromaEffectSetCommand = Command(nameof(ChromaEffectSetCommand));
    public static readonly byte ChromaBrightnessGetCommand = Command(nameof(ChromaBrightnessGetCommand));
    public static readonly byte ChromaBrightnessSetCommand = Command(nameof(ChromaBrightnessSetCommand));
    public static readonly byte ChromaBreathingColorGetCommand = Command(nameof(ChromaBreathingColorGetCommand));
    public static readonly byte ChromaBreathingColorSetCommand = Command(nameof(ChromaBreathingColorSetCommand));
    public static readonly byte ChromaStaticColorGetCommand = Command(nameof(ChromaStaticColorGetCommand));
    public static readonly byte ChromaStaticColorSetCommand = Command(nameof(ChromaStaticColorSetCommand));
    public static readonly byte ChromaAudioMeterColorGetCommand = Command(nameof(ChromaAudioMeterColorGetCommand));
    public static readonly byte ChromaAudioMeterColorSetCommand = Command(nameof(ChromaAudioMeterColorSetCommand));
    public static readonly byte BassGetCommand = Command(nameof(BassGetCommand));
    public static readonly byte BassSetCommand = Command(nameof(BassSetCommand));
    public static readonly byte HapticsGetCommand = Command(nameof(HapticsGetCommand));
    public static readonly byte HapticsSetCommand = Command(nameof(HapticsSetCommand));
    public static readonly byte MicEqPresetGetCommand = Command(nameof(MicEqPresetGetCommand));
    public static readonly byte MicEqPresetSetCommand = Command(nameof(MicEqPresetSetCommand));
    public static readonly byte MicCustomEqBandsGetCommand = Command(nameof(MicCustomEqBandsGetCommand));
    public static readonly byte MicCustomEqBandsSetCommand = Command(nameof(MicCustomEqBandsSetCommand));
    public static readonly byte ConnectionGetCommand = Command(nameof(ConnectionGetCommand));
    public static readonly byte ChargingGetCommand = Command(nameof(ChargingGetCommand));
    public static readonly byte CustomEqBandsGetCommand = Command(nameof(CustomEqBandsGetCommand));
    public static readonly byte CustomEqBandsSetCommand = Command(nameof(CustomEqBandsSetCommand));

    public const byte DefaultEqPreset = 0;
    public const byte CustomEqPreset = 255;

    public static readonly int ResponseHeaderLength = Frame["headerLength"].Integer(3, 32);
    internal static readonly int CommandOffset = Frame["command"].Integer(0, ResponseHeaderLength - 1);
    internal static readonly int TransferOffset = Frame["transfer"].Integer(0, ResponseHeaderLength - 1);
    internal static readonly int LengthOffset = Frame["length"].Integer(0, ResponseHeaderLength - 1);
    internal static readonly byte RequestType = Frame["requestType"].Byte();
    private static readonly byte[] ReplyTypes = Frame["replyTypes"].Array(2, 2).Select(x => x.Byte()).ToArray();

    static RazerAwBleProtocol()
    {
        if (new[] { CommandOffset, TransferOffset, LengthOffset }.Distinct().Count() != 3 ||
            ReplyTypes.Distinct().Count() != ReplyTypes.Length || ReplyTypes.Contains(RequestType))
            throw Frame.Error("invalid header fields or transfer types");
    }

    // protocolAudiowise.write accepts command responses (1) and notifications (2).
    public static bool IsResponseTransferType(byte value) =>
        ReplyTypes.Contains(value);

    public static byte[] CreateBatteryRequest() => CreateReadRequest(BatteryCommand);

    public static readonly byte BatteryCommand = Command(nameof(BatteryCommand));

    public static byte[] CreateReadRequest(byte command) => CreateWriteRequest(command, ReadOnlySpan<byte>.Empty);

    public static byte[] CreateWriteRequest(byte command, byte value) =>
        CreateWriteRequest(command, [value]);

    public static byte[] CreateWriteRequest(byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(payload));
        var frame = new byte[ResponseHeaderLength + payload.Length];
        frame[CommandOffset] = command;
        frame[TransferOffset] = RequestType;
        frame[LengthOffset] = (byte)payload.Length;
        payload.CopyTo(frame.AsSpan(ResponseHeaderLength));
        return frame;
    }

    public static byte[] CreateEqBandsRequest(IReadOnlyList<sbyte> levels) =>
        CreateEqBandsRequest(CustomEqBandsSetCommand, levels);

    public static byte[] CreateMicEqBandsRequest(IReadOnlyList<sbyte> levels) =>
        CreateEqBandsRequest(MicCustomEqBandsSetCommand, levels);

    private static byte[] CreateEqBandsRequest(byte command, IReadOnlyList<sbyte> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (levels.Count != CustomEqBandCount)
        {
            throw new ArgumentException(
                $"Exactly {CustomEqBandCount} EQ bands are required.", nameof(levels));
        }

        var payload = new byte[CustomEqBandCount];
        for (var index = 0; index < CustomEqBandCount; index++)
        {
            var level = levels[index];
            if (level < -EqBias || level > EqBias)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(levels), level, "EQ levels must be between -5 and +5 dB.");
            }

            payload[index] = (byte)(level + EqBias);
        }

        return CreateWriteRequest(command, payload);
    }

    /// <summary>
    /// Parses one notification. Payload length 1 is a headset level, length 2 is
    /// right/left earbud levels; anything else is not a battery reply.
    /// </summary>
    public static bool TryParseBattery(ReadOnlySpan<byte> notification, out RazerAwBatteryState state)
    {
        state = default;
        if (!TryGetPayload(notification, BatteryCommand, out var payload))
        {
            return false;
        }

        switch (payload.Length)
        {
            case 1 when HeadsetOffset < payload.Length && payload[HeadsetOffset] <= 100:
                state = new RazerAwBatteryState(payload[HeadsetOffset], null, null);
                return true;
            case 2 when Math.Max(RightOffset, LeftOffset) < payload.Length && payload[RightOffset] <= 100 && payload[LeftOffset] <= 100:
                state = new RazerAwBatteryState(null, payload[RightOffset], payload[LeftOffset]);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Parses a one-byte control reply such as the master-volume level or the
    /// auto-power-off minutes. The bundle reads <c>data[0]</c> for all of these.
    /// </summary>
    public static bool TryParseByteReply(
        ReadOnlySpan<byte> notification,
        byte command,
        out byte value)
    {
        value = 0;
        if (!TryGetPayload(notification, command, out var payload) || payload.Length != ValueOffset + 1)
        {
            return false;
        }

        value = payload[ValueOffset];
        return true;
    }

    public static readonly int[] AutoPowerOffMinuteOptions =
        Payload["autoPowerOffMinutes"].Array(1, 255).Select(x => x.Integer(0, ushort.MaxValue)).ToArray();

    /// <summary>The AudioAWBLE override stores an index into the minute options.</summary>
    public static bool TryParseAutoPowerOff(
        ReadOnlySpan<byte> notification,
        out int minutes)
    {
        minutes = 0;
        if (!TryParseByteReply(notification, AutoPowerOffGetCommand, out var value) ||
            value >= AutoPowerOffMinuteOptions.Length)
        {
            return false;
        }

        minutes = AutoPowerOffMinuteOptions[value];
        return true;
    }

    /// <summary>Maps a selectable minute value back to the wire index.</summary>
    public static byte AutoPowerOffOptionIndex(int minutes)
    {
        var index = Array.IndexOf(AutoPowerOffMinuteOptions, minutes);
        return index < 0
            ? throw new ArgumentOutOfRangeException(nameof(minutes))
            : (byte)index;
    }

    /// <summary>
    /// Setter replies carry the result code in <c>data[0]</c>; 0 is successful.
    /// </summary>
    public static bool TryParseWriteAck(
        ReadOnlySpan<byte> notification,
        byte command,
        out byte status) =>
        TryParseByteReply(notification, command, out status);

    /// <summary>
    /// Some setters return the applied value instead of a status byte; only the
    /// frame header is common to every reply.
    /// </summary>
    public static bool IsReplyForCommand(ReadOnlySpan<byte> notification, byte command) =>
        notification.Length >= ResponseHeaderLength &&
        notification[CommandOffset] == command &&
        IsResponseTransferType(notification[TransferOffset]) &&
        notification.Length >= ResponseHeaderLength + notification[LengthOffset];

    public static bool TryParseFirmware(
        ReadOnlySpan<byte> notification,
        out RazerAwFirmwareVersion version)
    {
        version = default;
        if (!TryGetPayload(notification, FirmwareGetCommand, out var payload) ||
            payload.Length != FirmwareOffsets.Max() + 1)
        {
            return false;
        }

        version = new RazerAwFirmwareVersion(payload[FirmwareOffsets[0]], payload[FirmwareOffsets[1]], payload[FirmwareOffsets[2]], payload[FirmwareOffsets[3]]);
        return true;
    }

    public static bool TryParseSerial(ReadOnlySpan<byte> notification, out string serial)
    {
        serial = string.Empty;
        if (!TryGetPayload(notification, SerialGetCommand, out var payload) ||
            payload.Length == 0)
        {
            return false;
        }

        var builder = new StringBuilder(payload.Length);
        foreach (var value in payload)
        {
            if (value is >= 32 and < 127)
            {
                builder.Append((char)value);
            }
        }

        if (builder.Length == 0)
        {
            return false;
        }

        serial = builder.ToString();
        return true;
    }

    public static bool TryParseConnection(
        ReadOnlySpan<byte> notification,
        out RazerAwConnectionState state)
    {
        state = default;
        if (!TryGetPayload(notification, ConnectionGetCommand, out var payload))
        {
            return false;
        }

        if (payload.Length == 1)
        {
            if (HeadsetOffset >= payload.Length || payload[HeadsetOffset] > (byte)RazerAwHeadsetConnectionStatus.DongleConnected)
            {
                return false;
            }

            state = new RazerAwConnectionState(
                (RazerAwHeadsetConnectionStatus)payload[HeadsetOffset], null, null);
            return true;
        }

        if (payload.Length == 2)
        {
            if (Math.Max(RightOffset, LeftOffset) >= payload.Length ||
                payload[RightOffset] > (byte)RazerAwEarbudConnectionStatus.NoConnection ||
                payload[LeftOffset] > (byte)RazerAwEarbudConnectionStatus.NoConnection)
            {
                return false;
            }

            state = new RazerAwConnectionState(
                null,
                (RazerAwEarbudConnectionStatus)payload[RightOffset],
                (RazerAwEarbudConnectionStatus)payload[LeftOffset]);
            return true;
        }

        return false;
    }

    public static bool TryParseCharging(
        ReadOnlySpan<byte> notification,
        out RazerAwChargingStatus status)
    {
        status = default;
        if (!TryParseByteReply(notification, ChargingGetCommand, out var value) ||
            value > (byte)RazerAwChargingStatus.ChargingFailed)
        {
            return false;
        }

        status = (RazerAwChargingStatus)value;
        return true;
    }

    public static bool TryParseEqBands(
        ReadOnlySpan<byte> notification,
        out IReadOnlyList<sbyte> levels) =>
        TryParseEqBands(notification, CustomEqBandsGetCommand, out levels);

    public static bool TryParseMicEqBands(
        ReadOnlySpan<byte> notification,
        out IReadOnlyList<sbyte> levels) =>
        TryParseEqBands(notification, MicCustomEqBandsGetCommand, out levels);

    private static bool TryParseEqBands(
        ReadOnlySpan<byte> notification,
        byte command,
        out IReadOnlyList<sbyte> levels)
    {
        levels = [];
        if (!TryGetPayload(notification, command, out var payload) ||
            payload.Length != CustomEqBandCount)
        {
            return false;
        }

        var result = new sbyte[CustomEqBandCount];
        for (var index = 0; index < CustomEqBandCount; index++)
        {
            if (payload[index] > EqBias * 2)
            {
                return false;
            }

            result[index] = (sbyte)(payload[index] - EqBias);
        }

        levels = result;
        return true;
    }

    public static byte SidetonePercentToRaw(int percent)
    {
        var raw = (byte)(Math.Clamp(percent, 0, 100) * SidetoneMaximum / 100);
        // Preserve rounded getter values on profile replay (raw 8 -> 53% -> raw 8).
        return raw < SidetoneMaximum && SidetoneRawToPercent((byte)(raw + 1)) == percent ? (byte)(raw + 1) : raw;
    }

    public static byte SidetoneRawToPercent(byte raw) =>
        (byte)Math.Round(raw * 100d / SidetoneMaximum);

    public static byte ChromaPercentToRaw(int percent) =>
        (byte)(Math.Clamp(percent, 0, 100) * 255 / 100);

    public static byte ChromaRawToPercent(byte raw) =>
        (byte)Math.Round(raw * 100d / 255d);

    public static byte[] CreateChromaEffectRequest(RazerAwChromaEffect effect)
    {
        if (effect is RazerAwChromaEffect.Static or RazerAwChromaEffect.Breathing or
            RazerAwChromaEffect.AudioMeter)
        {
            throw new ArgumentException(
                "Static, breathing and audio-meter effects use their color command.",
                nameof(effect));
        }

        return CreateWriteRequest(ChromaEffectSetCommand, (byte)effect);
    }

    public static byte[] CreateChromaStaticColorRequest(ReadOnlySpan<byte> color)
    {
        RequireRgb(color, nameof(color));
        return CreateWriteRequest(ChromaStaticColorSetCommand, color);
    }

    public static byte[] CreateChromaBreathingColorRequest(
        ReadOnlySpan<byte> primary,
        ReadOnlySpan<byte> secondary)
    {
        RequireRgb(primary, nameof(primary));
        RequireRgb(secondary, nameof(secondary));
        var payload = new byte[6];
        primary.CopyTo(payload);
        secondary.CopyTo(payload.AsSpan(3));
        return CreateWriteRequest(ChromaBreathingColorSetCommand, payload);
    }

    public static byte[] CreateChromaAudioMeterColorRequest(ReadOnlySpan<byte> color)
    {
        RequireRgb(color, nameof(color));
        return CreateWriteRequest(ChromaAudioMeterColorSetCommand, color);
    }

    public static bool TryParseChromaEffect(
        ReadOnlySpan<byte> notification,
        out RazerAwChromaEffect effect,
        out byte[] inlineColor)
    {
        effect = default;
        inlineColor = [];
        if (!TryGetPayload(notification, ChromaEffectGetCommand, out var payload) ||
            payload.Length == 0)
        {
            return false;
        }

        var value = payload[0];
        if (value is not (0 or 1 or 2 or 3 or 4 or 5 or 255))
        {
            return false;
        }

        effect = (RazerAwChromaEffect)value;
        inlineColor = payload[1..].ToArray();
        return true;
    }

    public static bool TryParseChromaColor(
        ReadOnlySpan<byte> notification,
        byte command,
        int expectedLength,
        out byte[] color)
    {
        color = [];
        if (expectedLength is not (3 or 6) ||
            !TryGetPayload(notification, command, out var payload) ||
            payload.Length != expectedLength)
        {
            return false;
        }

        color = payload.ToArray();
        return true;
    }

    public static bool IsCustomEqPreset(byte preset) => preset == CustomEqPreset;

    // Kitty product bundles expose default/amplified/vocal/bass/clarity/custom only.
    public static bool IsKnownEqPreset(byte preset) =>
        preset <= 4 || preset == CustomEqPreset;

    public static bool IsKnownMicEqPreset(byte preset) =>
        preset is 0 or 1 or 2 or 3 or 255;

    private static void RequireRgb(ReadOnlySpan<byte> color, string parameterName)
    {
        if (color.Length != 3)
        {
            throw new ArgumentException("An RGB color needs exactly three bytes.", parameterName);
        }
    }

    private static bool TryGetPayload(
        ReadOnlySpan<byte> notification,
        byte command,
        out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (!IsReplyForCommand(notification, command))
        {
            return false;
        }

        payload = notification.Slice(ResponseHeaderLength, notification[LengthOffset]);
        return true;
    }
}
