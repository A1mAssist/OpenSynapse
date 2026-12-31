using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerApBleStatus : byte
{
    New = 0,
    Busy = 1,
    Success = 2,
    Fail = 3,
    Timeout = 4,
    UnsupportedCommand = 5,
    UnsupportedProfile = 6,
    UnsupportedTarget = 7,
    GrabControl = 8,
    NotSupportedInCurrentMode = 9,
    Broadcast = 10,
    Unknown = 255,
}

public enum RazerApBleAudioDeviceType : byte
{
    Speaker = 1,
    Microphone = 2,
    Sidetone = 3,
}

public enum RazerApBleChromaEffect : byte
{
    Off = 0,
    Static = 1,
    Breathing = 2,
    Spectrum = 3,
    Wave = 4,
    Starlight = 7,
    Fire = 9,
    AudioMeter = 10,
    Wheel = 12,
}

public enum RazerApBleAudioSource : byte
{
    Bluetooth = 0,
    Dongle = 1,
    Usb = 2,
    Analog = 3,
}

public sealed record RazerApBleResponse(
    byte Status,
    byte Routing,
    byte TransactionId,
    ushort Command,
    byte[] Payload)
{
    public bool IsSuccess => Status == (byte)RazerApBleStatus.Success;

    public bool IsUnsupported =>
        Status is (byte)RazerApBleStatus.UnsupportedCommand or
            (byte)RazerApBleStatus.UnsupportedProfile or
            (byte)RazerApBleStatus.UnsupportedTarget or
            (byte)RazerApBleStatus.NotSupportedInCurrentMode;
}

/// <summary>
/// Razer Audio 10.35 AP-BLE: 00 | 60|profile | 00 | txn | len16BE | class | id |
/// payload | XOR(frame[2..]) | 00. Replies mirror the header with the status first.
/// </summary>
public static class RazerApBleProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-ap-ble")
        .Object("frame", "commands", "gatt", "payload");
    private static readonly PackJson Frame = Definition["frame"].Object("headerLength", "status", "routing", "reserved", "transaction", "length", "command", "routeMask", "routeValue", "maximumTransaction", "maximumProfile", "checksumStart", "trailerLength", "requestStatus", "constant", "replyMaxStatus", "replyMinStatus");
    private static readonly PackJson Gatt = Definition["gatt"].Object(nameof(GenericWriteUuid), nameof(GenericNotifyUuid), nameof(LegacyWriteUuid), nameof(LegacyNotifyUuid), nameof(LegacyExternalNotifyUuid), nameof(AirohaServiceUuid), nameof(AirohaWriteUuid), nameof(AirohaNotifyUuid), nameof(AirohaNotify2Uuid), nameof(AirohaControlUuid), nameof(AirohaExternalNotifyUuid));
    private static readonly PackJson Commands = Definition["commands"].Object(
        nameof(FirmwareGet), nameof(SerialGet), nameof(BatteryGet), nameof(ChargingGet),
        nameof(ConnectionGet), nameof(EqPresetGet), nameof(EqPresetSet), nameof(EqCustomGet),
        nameof(EqCustomSet), nameof(ThxGet), nameof(ThxSet), nameof(VolumeGet),
        nameof(VolumeSet), nameof(MuteGet), nameof(MuteSet), nameof(DndGet),
        nameof(DndSet), nameof(AncGet), nameof(AncSet), nameof(GameModeGet),
        nameof(GameModeSet), nameof(MultipointGet), nameof(MultipointSet), nameof(MicNoiseReductionGet),
        nameof(MicNoiseReductionSet), nameof(VoicePromptGet), nameof(VoicePromptSet), nameof(GestureGet),
        nameof(GestureSet), nameof(WearingGet), nameof(FitTestGet), nameof(FitTestSet),
        nameof(PlayPauseGet), nameof(PlayPauseSet), nameof(AudioSourceGet), nameof(AudioSourceSet),
        nameof(AutoPowerOffStatusGet), nameof(AutoPowerOffStatusSet), nameof(AutoPowerOffValueGet), nameof(AutoPowerOffValueSet),
        nameof(ChromaModeGet), nameof(ChromaModeSet), nameof(ChromaBrightnessGet), nameof(ChromaBrightnessSet),
        nameof(FactoryReset));
    private static readonly PackJson Payload = Definition["payload"].Object(
        "battery", "charging", "boolean", "mute", "voicePromptFallback", "thx",
        "volume", "brightness", "firmware", "connection", "anc", "eqTarget",
        "eqStart", "eqBandCount", "eqNeutral", "eqNegativeFlag", "eqWrite", "chromaWrite",
        "chromaMinimumLength");
    private static ushort Command(string name) => (ushort)Commands[name].Integer(0, ushort.MaxValue);
    public static readonly Guid GenericWriteUuid = Guid.Parse(Gatt[nameof(GenericWriteUuid)].Text());
    public static readonly Guid GenericNotifyUuid = Guid.Parse(Gatt[nameof(GenericNotifyUuid)].Text());

    public static readonly Guid LegacyWriteUuid = Guid.Parse(Gatt[nameof(LegacyWriteUuid)].Text());
    public static readonly Guid LegacyNotifyUuid = Guid.Parse(Gatt[nameof(LegacyNotifyUuid)].Text());
    public static readonly Guid LegacyExternalNotifyUuid = Guid.Parse(Gatt[nameof(LegacyExternalNotifyUuid)].Text());

    public static readonly Guid AirohaServiceUuid = Guid.Parse(Gatt[nameof(AirohaServiceUuid)].Text());
    public static readonly Guid AirohaWriteUuid = Guid.Parse(Gatt[nameof(AirohaWriteUuid)].Text());
    public static readonly Guid AirohaNotifyUuid = Guid.Parse(Gatt[nameof(AirohaNotifyUuid)].Text());
    public static readonly Guid AirohaNotify2Uuid = Guid.Parse(Gatt[nameof(AirohaNotify2Uuid)].Text());
    public static readonly Guid AirohaControlUuid = Guid.Parse(Gatt[nameof(AirohaControlUuid)].Text());
    public static readonly Guid AirohaExternalNotifyUuid = Guid.Parse(Gatt[nameof(AirohaExternalNotifyUuid)].Text());

    /// <summary>Write/notify pairs seen on Razer audio GATT services.</summary>
    public static readonly (Guid Write, Guid Notify, Guid? External)[] GattLayouts =
    [
        (GenericWriteUuid, GenericNotifyUuid, null),
        (LegacyWriteUuid, LegacyNotifyUuid, LegacyExternalNotifyUuid),
        (AirohaWriteUuid, AirohaNotifyUuid, AirohaExternalNotifyUuid),
        (AirohaWriteUuid, AirohaControlUuid, AirohaExternalNotifyUuid),
    ];

    public static readonly int HeaderLength = Frame["headerLength"].Integer(8, 32);
    private static readonly int StatusOffset = Frame["status"].Integer(0, HeaderLength - 1);
    private static readonly int RoutingOffset = Frame["routing"].Integer(0, HeaderLength - 1);
    private static readonly int ReservedOffset = Frame["reserved"].Integer(0, HeaderLength - 1);
    private static readonly int TransactionOffset = Frame["transaction"].Integer(0, HeaderLength - 1);
    private static readonly int LengthOffset = Frame["length"].Integer(0, HeaderLength - 2);
    private static readonly int CommandOffset = Frame["command"].Integer(0, HeaderLength - 2);
    private static readonly byte RouteMask = Frame["routeMask"].Byte();
    private static readonly byte RouteValue = Frame["routeValue"].Byte();
    private static readonly byte MaximumProfile = Frame["maximumProfile"].Byte();
    private static readonly int ChecksumStart = Frame["checksumStart"].Integer(0, HeaderLength);
    private static readonly int TrailerLength = Frame["trailerLength"].Integer(2, 2);
    private static readonly byte RequestStatus = Frame["requestStatus"].Byte();
    private static readonly byte Constant = Frame["constant"].Byte();
    private static readonly byte ReplyMaxStatus = Frame["replyMaxStatus"].Byte();
    private static readonly byte ReplyMinStatus = Frame["replyMinStatus"].Byte();

    static RazerApBleProtocol()
    {
        if (new[] { StatusOffset, RoutingOffset, ReservedOffset, TransactionOffset, LengthOffset,
                LengthOffset + 1, CommandOffset, CommandOffset + 1 }.Distinct().Count() != 8 ||
            (RouteValue & RouteMask) != RouteValue || (RouteMask & MaximumProfile) != 0 ||
            MaximumTransactionId == 0 || ReplyMinStatus >= ReplyMaxStatus)
            throw Frame.Error("invalid header fields or routing");
    }
    public static readonly byte MaximumTransactionId = Frame["maximumTransaction"].Byte();
    public const byte DefaultProfile = 0;
    public const byte StereoState = 2;
    public const byte ThxSpatialState = 1;

    public static readonly ushort FirmwareGet = Command(nameof(FirmwareGet));
    public static readonly ushort SerialGet = Command(nameof(SerialGet));
    public static readonly ushort BatteryGet = Command(nameof(BatteryGet));
    public static readonly ushort ChargingGet = Command(nameof(ChargingGet));
    public static readonly ushort ConnectionGet = Command(nameof(ConnectionGet));

    public static readonly ushort EqPresetGet = Command(nameof(EqPresetGet));
    public static readonly ushort EqPresetSet = Command(nameof(EqPresetSet));
    public static readonly ushort EqCustomGet = Command(nameof(EqCustomGet));
    public static readonly ushort EqCustomSet = Command(nameof(EqCustomSet));
    public static readonly ushort ThxGet = Command(nameof(ThxGet));
    public static readonly ushort ThxSet = Command(nameof(ThxSet));
    public static readonly ushort VolumeGet = Command(nameof(VolumeGet));
    public static readonly ushort VolumeSet = Command(nameof(VolumeSet));
    public static readonly ushort MuteGet = Command(nameof(MuteGet));
    public static readonly ushort MuteSet = Command(nameof(MuteSet));
    public static readonly ushort DndGet = Command(nameof(DndGet));
    public static readonly ushort DndSet = Command(nameof(DndSet));
    public static readonly ushort AncGet = Command(nameof(AncGet));
    public static readonly ushort AncSet = Command(nameof(AncSet));
    public static readonly ushort GameModeGet = Command(nameof(GameModeGet));
    public static readonly ushort GameModeSet = Command(nameof(GameModeSet));
    public static readonly ushort MultipointGet = Command(nameof(MultipointGet));
    public static readonly ushort MultipointSet = Command(nameof(MultipointSet));
    public static readonly ushort MicNoiseReductionGet = Command(nameof(MicNoiseReductionGet));
    public static readonly ushort MicNoiseReductionSet = Command(nameof(MicNoiseReductionSet));
    public static readonly ushort VoicePromptGet = Command(nameof(VoicePromptGet));
    public static readonly ushort VoicePromptSet = Command(nameof(VoicePromptSet));
    public static readonly ushort GestureGet = Command(nameof(GestureGet));
    public static readonly ushort GestureSet = Command(nameof(GestureSet));
    public static readonly ushort WearingGet = Command(nameof(WearingGet));
    public static readonly ushort FitTestGet = Command(nameof(FitTestGet));
    public static readonly ushort FitTestSet = Command(nameof(FitTestSet));
    public static readonly ushort PlayPauseGet = Command(nameof(PlayPauseGet));
    public static readonly ushort PlayPauseSet = Command(nameof(PlayPauseSet));
    public static readonly ushort AudioSourceGet = Command(nameof(AudioSourceGet));
    public static readonly ushort AudioSourceSet = Command(nameof(AudioSourceSet));
    public static readonly ushort AutoPowerOffStatusGet = Command(nameof(AutoPowerOffStatusGet));
    public static readonly ushort AutoPowerOffStatusSet = Command(nameof(AutoPowerOffStatusSet));
    public static readonly ushort AutoPowerOffValueGet = Command(nameof(AutoPowerOffValueGet));
    public static readonly ushort AutoPowerOffValueSet = Command(nameof(AutoPowerOffValueSet));
    public static readonly ushort ChromaModeGet = Command(nameof(ChromaModeGet));
    public static readonly ushort ChromaModeSet = Command(nameof(ChromaModeSet));
    public static readonly ushort ChromaBrightnessGet = Command(nameof(ChromaBrightnessGet));
    public static readonly ushort ChromaBrightnessSet = Command(nameof(ChromaBrightnessSet));
    public static readonly ushort FactoryReset = Command(nameof(FactoryReset));

    public static byte ClassOf(ushort command) => (byte)(command >> 8);

    public static byte IdOf(ushort command) => (byte)command;

    public static byte[] CreateFrame(
        byte profile,
        byte transactionId,
        ushort command,
        ReadOnlySpan<byte> payload = default)
    {
        if (profile > MaximumProfile)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), "AP-BLE profiles are 0..31.");
        }
        if (transactionId == 0 || transactionId > MaximumTransactionId)
        {
            throw new ArgumentOutOfRangeException(
                nameof(transactionId), "AP-BLE transactions are 1..31.");
        }
        if (payload.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "AP-BLE payloads fit in 16 bits.");
        }

        var frame = new byte[HeaderLength + payload.Length + TrailerLength];
        frame[StatusOffset] = RequestStatus;
        frame[RoutingOffset] = (byte)(RouteValue | profile);
        frame[ReservedOffset] = Constant;
        frame[TransactionOffset] = transactionId;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(LengthOffset), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(CommandOffset), command);
        payload.CopyTo(frame.AsSpan(HeaderLength));

        var checksum = 0;
        for (var index = ChecksumStart; index < HeaderLength + payload.Length; index++)
        {
            checksum ^= frame[index];
        }

        frame[^2] = (byte)checksum;
        frame[^1] = Constant;
        return frame;
    }

    public static byte[] CreateRead(byte transactionId, ushort command, byte profile = DefaultProfile) =>
        CreateFrame(profile, transactionId, command);

    public static byte[] CreateSet(
        byte transactionId,
        ushort command,
        ReadOnlySpan<byte> payload,
        byte profile = DefaultProfile) =>
        CreateFrame(profile, transactionId, command, payload);

    /// <summary>Consumes one complete reply; returns false when the buffer only has a fragment.</summary>
    public static bool TryTakeResponse(List<byte> buffer, out RazerApBleResponse response)
    {
        response = default!;
        while (buffer.Count >= HeaderLength)
        {
            // A trailer can arrive after its body was consumed; resync before reading length.
            if (buffer[StatusOffset] > ReplyMaxStatus ||
                (buffer[RoutingOffset] & RouteMask) != RouteValue || buffer[ReservedOffset] != Constant ||
                buffer[TransactionOffset] > MaximumTransactionId)
            {
                buffer.RemoveAt(0);
                continue;
            }

            var length = (buffer[LengthOffset] << 8) | buffer[LengthOffset + 1];
            var bodyEnd = HeaderLength + length;
            if (buffer.Count < bodyEnd)
            {
                return false;
            }

            // The iOS parser reads 8+len and ignores the tail. Accept the request-style
            // XOR+0x00 trailer when it is present, but do not require it.
            var total = bodyEnd;
            if (buffer.Count >= bodyEnd + TrailerLength &&
                buffer[bodyEnd + 1] == Constant &&
                Checksum(buffer, ChecksumStart, bodyEnd) == buffer[bodyEnd])
            {
                total = bodyEnd + TrailerLength;
            }

            var frame = buffer.GetRange(0, total).ToArray();
            buffer.RemoveRange(0, total);
            response = new RazerApBleResponse(
                frame[StatusOffset],
                frame[RoutingOffset],
                frame[TransactionOffset],
                BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(CommandOffset)),
                frame.AsSpan(HeaderLength, length).ToArray());
            return true;
        }

        return false;
    }

    internal static bool IsReplyForRequest(RazerApBleResponse response, ReadOnlySpan<byte> request) =>
        request.Length >= HeaderLength &&
        response.Status >= ReplyMinStatus && response.Status < ReplyMaxStatus &&
        response.Routing == request[RoutingOffset] && response.TransactionId == request[TransactionOffset] &&
        response.Command == BinaryPrimitives.ReadUInt16BigEndian(request[CommandOffset..]);

    private static byte Checksum(IReadOnlyList<byte> buffer, int start, int end)
    {
        var checksum = 0;
        for (var index = start; index < end; index++)
        {
            checksum ^= buffer[index];
        }

        return (byte)checksum;
    }

    private static readonly int Battery = Payload["battery"].Byte();
    private static readonly int Charging = Payload["charging"].Byte();
    private static readonly int Boolean = Payload["boolean"].Byte();
    private static readonly int Mute = Payload["mute"].Byte();
    private static readonly int VoicePromptFallback = Payload["voicePromptFallback"].Byte();
    private static readonly int Thx = Payload["thx"].Byte();
    private static readonly int Volume = Payload["volume"].Byte();
    private static readonly int Brightness = Payload["brightness"].Byte();
    private static readonly int EqTarget = Payload["eqTarget"].Byte();
    private static readonly int EqStart = Payload["eqStart"].Byte();
    private static readonly int EqBandCount = Payload["eqBandCount"].Byte();
    private static readonly int EqNeutral = Payload["eqNeutral"].Byte();
    private static readonly int EqNegativeFlag = Payload["eqNegativeFlag"].Byte();
    private static readonly int ChromaMinimumLength = Payload["chromaMinimumLength"].Byte();
    private static readonly int[] FirmwareFields = Payload["firmware"].Array(4, 4).Select(x => (int)x.Byte()).ToArray();
    private static readonly int[] ConnectionFields = Payload["connection"].Array(2, 2).Select(x => (int)x.Byte()).ToArray();
    private static readonly int[] AncFields = Payload["anc"].Array(2, 2).Select(x => (int)x.Byte()).ToArray();
    private static readonly int[] EqWriteFields = Payload["eqWrite"].Array(3, 3).Select(x => (int)x.Byte()).ToArray();
    private static readonly int[] ChromaWriteFields = Payload["chromaWrite"].Array(7, 7).Select(x => (int)x.Byte()).ToArray();

    public static int ReadBatteryPercent(ReadOnlySpan<byte> payload) =>
        payload.Length > Battery
            ? payload[Battery]
            : throw new InvalidDataException("AP-BLE battery reply is empty.");

    public static bool? ReadCharging(ReadOnlySpan<byte> payload) =>
        payload.Length > Charging ? payload[Charging] == 1 : null;

    public static Version ReadFirmware(ReadOnlySpan<byte> payload) =>
        payload.Length > FirmwareFields.Max()
            ? new Version(payload[FirmwareFields[0]], payload[FirmwareFields[1]], payload[FirmwareFields[2]], payload[FirmwareFields[3]])
            : throw new InvalidDataException("AP-BLE firmware reply is too short.");

    public static string ReadSerial(ReadOnlySpan<byte> payload)
    {
        var chars = new List<char>(payload.Length);
        foreach (var value in payload)
        {
            if (value is >= 32 and < 127)
            {
                chars.Add((char)value);
            }
        }

        return new string(chars.ToArray());
    }

    /// <summary>Bool getters carry the value at data[1] (len &gt;= 2).</summary>
    public static bool ReadBoolean(ReadOnlySpan<byte> payload) =>
        payload.Length > Boolean
            ? payload[Boolean] == 1
            : throw new InvalidDataException("AP-BLE boolean reply is too short.");

    public static bool ReadMute(ReadOnlySpan<byte> payload) =>
        payload.Length > Mute && payload[Mute] <= 1
            ? payload[Mute] == 1
            : throw new InvalidDataException("AP-BLE mute reply has no known state.");

    public static bool ReadVoicePrompt(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > Mute && payload[Mute] <= 1) return payload[Mute] == 1;
        if (payload.Length > VoicePromptFallback && payload[VoicePromptFallback] <= 1) return payload[VoicePromptFallback] == 1;
        throw new InvalidDataException("AP-BLE voice prompt reply has no known state.");
    }

    public static byte[] ReadCustomEq(ReadOnlySpan<byte> payload, RazerApBleAudioDeviceType type)
    {
        if (payload.Length < Math.Max(EqTarget + 1, EqStart + EqBandCount) || payload[EqTarget] != (byte)type)
            throw new InvalidDataException("AP-BLE custom EQ reply has the wrong target or band count.");
        return payload.Slice(EqStart, EqBandCount).ToArray();
    }

    public static byte[] CreateCustomEqPayload(byte profile, RazerApBleAudioDeviceType type, ReadOnlySpan<byte> bands)
    {
        if (!Enum.IsDefined(type)) throw new ArgumentOutOfRangeException(nameof(type));
        if (bands.Length != EqBandCount) throw new ArgumentException("AP-BLE custom EQ requires ten bands.", nameof(bands));
        var payload = new byte[Math.Max(Math.Max(EqWriteFields[0], EqWriteFields[1]) + 1, EqWriteFields[2] + bands.Length)];
        payload[EqWriteFields[0]] = profile;
        payload[EqWriteFields[1]] = (byte)type;
        bands.CopyTo(payload.AsSpan(EqWriteFields[2]));
        return payload;
    }

    // RzMobileAudioBLE APBLECustomEqBandMapper, 0x75B9DC: UI 0..12, neutral 6.
    public static byte EncodeEqLevel(int level) => level switch
    {
        >= 0 when level < EqNeutral => (byte)(EqNegativeFlag + EqNeutral - level),
        _ when level >= EqNeutral && level <= EqNeutral * 2 => (byte)(level - EqNeutral),
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    public static int DecodeEqLevel(byte value) => value switch
    {
        _ when value <= EqNeutral => value + EqNeutral,
        _ when value > EqNegativeFlag && value <= EqNegativeFlag + EqNeutral => EqNegativeFlag + EqNeutral - value,
        _ => throw new InvalidDataException($"Unknown AP-BLE EQ level 0x{value:X2}."),
    };

    public static bool ReadThx(ReadOnlySpan<byte> payload) =>
        payload.Length > Thx
            ? payload[Thx] == 1
            : throw new InvalidDataException("AP-BLE THX reply is too short.");

    /// <summary>
    /// Returns the bitfield from the iOS parser: low byte = connected flag,
    /// high byte = ConnectionType.
    /// </summary>
    public static ushort ReadConnection(ReadOnlySpan<byte> payload) =>
        payload.Length > Math.Max(ConnectionFields[0], ConnectionFields[1])
            ? (ushort)(payload[ConnectionFields[0]] | (payload[ConnectionFields[1]] << 8))
            : throw new InvalidDataException("AP-BLE connection reply is too short.");

    /// <summary>Volume getters carry the value at data[2] (len &gt;= 3).</summary>
    public static byte ReadVolume(ReadOnlySpan<byte> payload) =>
        payload.Length > Volume
            ? payload[Volume]
            : throw new InvalidDataException("AP-BLE volume reply is too short.");

    /// <summary>Chroma brightness carries the value at data[2] (len &gt;= 3).</summary>
    public static byte ReadChromaBrightness(ReadOnlySpan<byte> payload) =>
        payload.Length > Brightness
            ? payload[Brightness]
            : throw new InvalidDataException("AP-BLE brightness reply is too short.");

    public static (byte Mode, byte Level) ReadAnc(ReadOnlySpan<byte> payload)
    {
        if (payload.Length <= AncFields[0])
        {
            throw new InvalidDataException("AP-BLE ANC reply is too short.");
        }

        // Wire layout is [profile, mode, level]; the two-byte form omits level.
        return (payload[AncFields[0]], payload.Length > AncFields[1] ? payload[AncFields[1]] : (byte)0);
    }

    public static byte[] CreateAncPayload(byte profile, byte mode, byte level) =>
        [profile, mode, level];

    public static byte[] CreateVolumePayload(byte profile, RazerApBleAudioDeviceType type, int percent) =>
        [profile, (byte)type, (byte)Math.Clamp(percent, 0, 100)];

    public static byte[] CreateMutePayload(byte profile, RazerApBleAudioDeviceType type, bool muted) =>
        [profile, (byte)type, muted ? (byte)1 : (byte)0];

    public static byte[] CreateEqPresetPayload(RazerApBleAudioDeviceType type, byte group, byte preset) =>
        [(byte)type, group switch { 0 => (byte)0x00, 1 => (byte)0x01, 2 => (byte)0xFF, _ => group }, preset];

    public static byte[] CreateThxPayload(byte profile, bool enabled) =>
        [profile, (byte)RazerApBleAudioDeviceType.Speaker, enabled ? ThxSpatialState : StereoState];

    public static byte[] CreateChromaBrightnessPayload(byte profile, int percent) =>
        [profile, 0x00, (byte)Math.Clamp(percent, 0, 100)];

    public static byte[] CreateChromaEffectPayload(
        byte profile,
        RazerApBleChromaEffect effect,
        byte pattern,
        byte directionSpeed,
        ReadOnlySpan<byte> colors)
    {
        if (colors.Length % 3 != 0)
        {
            throw new ArgumentException("Chroma colors must be RGB triples.", nameof(colors));
        }

        var payload = new byte[Math.Max(ChromaMinimumLength, ChromaWriteFields[6] + colors.Length)];
        payload[ChromaWriteFields[0]] = profile;
        payload[ChromaWriteFields[1]] = 0;
        payload[ChromaWriteFields[2]] = (byte)effect;
        payload[ChromaWriteFields[3]] = pattern;
        payload[ChromaWriteFields[4]] = directionSpeed;
        payload[ChromaWriteFields[5]] = (byte)(colors.Length / 3);
        colors.CopyTo(payload.AsSpan(ChromaWriteFields[6]));
        return payload;
    }

    public static byte[] CreateAutoPowerOffValuePayload(int seconds)
    {
        var clamped = Math.Clamp(seconds, 0, ushort.MaxValue);
        return [(byte)(clamped >> 8), (byte)clamped];
    }
}
