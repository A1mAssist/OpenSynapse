using OpenSynapse.Core.DevicePacks;
using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// protocol40 headset channel selected by rzDevice40 / rzDevice40Headset /
/// rzDevice40HeadsetAiroha. The bundle builds 64-byte report id 2 with the
/// 0x60 transaction at byte 2, class/id/size at 5..8, payload at 9 and XOR of
/// bytes 3..61 at 62. The Airoha 0592/0593 pair only exposes battery and charging;
/// rzDevice40 (05B9 and the Hammerhead V3 HyperSpeed family) adds class 0x18 EQ,
/// microphone, sidetone and DND reads.
/// </summary>
public static class RazerProtocol40HeadsetProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-protocol40");
    internal static readonly HidSizedFrame Frame = new(Definition["frame"]);
    private static readonly byte AudioTransaction = Definition["audioTransaction"].Byte();
    private static readonly byte LightingTransaction = Definition["lightingTransaction"].Byte();
    private static readonly Dictionary<string, HidFeatureCommand> Commands = Definition["commands"].Element
        .EnumerateObject().ToDictionary(entry => entry.Name, entry => HidFeatureCommand.Parse(Definition["commands"][entry.Name]));
    private static readonly Dictionary<string, (int Offset, int Length)> ResponseFields = Definition["responseFields"].Element
        .EnumerateObject().ToDictionary(entry => entry.Name, entry =>
        {
            var field = Definition["responseFields"][entry.Name].Object("offset", "length");
            var offset = field["offset"].Integer(0, Frame.Capacity - 1);
            return (offset, field["length"].Integer(1, Frame.Capacity - offset));
        });

    public static byte ReportId => Frame.ReportId;
    public static int ReportLength => Frame.Length;

    private const byte LiveProfile = 0x00;
    private const byte TouchProfile = 0x01;
    private const byte SpeakerSource = 0x01;
    private const byte MicrophoneSource = 0x02;
    private const byte SidetoneSource = 0x03;

    public static bool IsSupported(ushort productId) =>
        productId is 0x0592 or 0x0593 or 0x05B9 or
            0x0A61 or 0x0A64 or 0x0A68 or 0x0A6C or 0x0A81;

    // 05B9's bundle proves EQ, microphone mute, sidetone and DND. The HyperSpeed
    // family shares the frame and EQ/DND read commands; its ANC and sidetone
    // flags need that PID's own bundle before they are exposed.
    public static bool SupportsEq(ushort productId) =>
        productId is 0x05B9 or 0x0A61 or 0x0A64 or 0x0A68 or 0x0A6C or 0x0A81;

    public static bool SupportsDnd(ushort productId) =>
        SupportsEq(productId);

    public static bool SupportsMic(ushort productId) => productId == 0x05B9;

    public static bool SupportsSidetone(ushort productId) => productId == 0x05B9;

    public static bool SupportsTouchControls(ushort productId) => productId == 0x0A61;

    public static readonly ushort[] TapSpeeds = [30, 60, 90, 120];

    public static bool IsValidTapSpeed(ushort milliseconds) =>
        TapSpeeds.Contains(milliseconds);

    // The Hammerhead V3 Chroma exposes the rzDevice40 frame only as a 64-byte FF14
    // feature report; its FF13 collection is 62 bytes, so Mxic64's output path
    // cannot address it.
    // BillieT3H also uses report-2 feature I/O for its class-18 controls.
    public static bool UsesFeatureReportChannel(ushort productId) => productId is 0x05B9 or 0x059F;

    // rzDevice40Headset.connectDevice writes [0,0,135] once to wake the HID channel.
    public static byte[] CreateConnect() => CreateRequest("connect");

    public static byte[] CreateGetBattery() => CreateRequest("battery");

    public static byte[] CreateGetCharging() => CreateRequest("charging");

    public static byte[] CreateGetEqPreset() =>
        CreateRequest("eq-preset", [LiveProfile, SpeakerSource]);

    public static byte[] CreateGetEqBands() =>
        CreateRequest("eq-bands", [LiveProfile, SpeakerSource]);

    public static byte[] CreateGetMicMute() =>
        CreateRequest("mic-state", [LiveProfile, MicrophoneSource, 0x00]);

    public static byte[] CreateGetSidetone() =>
        CreateRequest("mic-state", [LiveProfile, SidetoneSource, 0x00]);

    public static byte[] CreateGetDnd() =>
        CreateRequest("dnd", [TouchProfile]);

    public static byte[] CreateSetDnd(bool enabled) =>
        CreateRequest("set-dnd", [TouchProfile, enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetAudioGestureControl() =>
        CreateRequest("gesture", [TouchProfile]);

    public static byte[] CreateSetAudioGestureControl(bool enabled) =>
        CreateRequest("set-gesture", [TouchProfile, enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetTapSpeed() =>
        CreateRequest("tap-speed", [TouchProfile]);

    public static byte[] CreateSetTapSpeed(ushort milliseconds)
    {
        if (!IsValidTapSpeed(milliseconds))
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds),
                "Hammerhead V3 HyperSpeed tap speed must be 30, 60, 90 or 120 ms.");
        }

        return CreateRequest("set-tap-speed",
            [TouchProfile, 0x01, (byte)(milliseconds >> 8), (byte)milliseconds]);
    }

    // rzDevice40.connectDevice wakes the channel with [0,0,135] before any
    // class-specific command. Chroma uses the Mouse transaction, not 0x60.
    public static byte[] CreateChromaConnect() =>
        Frame.Encode(LightingTransaction, Commands["connect"], [], mirrorLength: false);

    // The Chroma engine ignores the 0x18 audio class. The bundle's
    // _createDataSend writes both the data size (3..4) and the packet size
    // (5..6) for an effect, while set-brightness leaves the data size at zero
    // and only announces the three-byte packet.
    public static byte[] CreateSetChromaEffect(
        byte effect,
        byte rate,
        ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length % 3 != 0)
        {
            throw new ArgumentException("A Chroma colour array must be RGB triplets.", nameof(rgb));
        }
        if (rgb.Length > Frame.Capacity - 6) throw new ArgumentOutOfRangeException(nameof(rgb));

        Span<byte> data = stackalloc byte[6 + rgb.Length];
        data[0] = 0x00; // live profile
        data[1] = 0x00; // all-region
        data[2] = effect;
        data[3] = 0x00; // flags
        data[4] = rate;
        data[5] = (byte)(rgb.Length / 3);
        rgb.CopyTo(data[6..]);
        return Frame.Encode(LightingTransaction, Commands["lighting-effect"], data, mirrorLength: true);
    }

    public static byte[] CreateSetChromaBrightness(byte percent)
    {
        Span<byte> data = [0x00, 0x00, (byte)Math.Clamp(percent * 255 / 100, 0, 255)];
        return Frame.Encode(LightingTransaction, Commands["lighting-brightness"], data, mirrorLength: false);
    }

    internal static byte[] CreateRequest(string operation, ReadOnlySpan<byte> data = default) =>
        Frame.Encode(AudioTransaction, Commands[operation], data, mirrorLength: false);

    public static bool TryReadValue(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        out byte[] value) => Frame.TryReadPayload(response, request, out value);

    // The bundle reports both earbud levels and takes the lower one; a headset
    // reply carries the same level in both bytes.
    public static byte ReadBatteryPercent(ReadOnlySpan<byte> value)
    {
        var levels = ReadField("battery", value);
        return Math.Min(Math.Min(levels[0], levels[1]), (byte)100);
    }

    public static bool ReadChargingStatus(ReadOnlySpan<byte> value) => ReadField("charging", value)[0] == 1;

    // rzDevice40 replies echo [profile, source, ...].
    public static byte ReadEqPreset(ReadOnlySpan<byte> value) => ReadField("eq-preset", value)[0];

    public static byte[] ReadEqBands(ReadOnlySpan<byte> value) => ReadField("eq-bands", value).ToArray();

    public static bool ReadMicMute(ReadOnlySpan<byte> value) => ReadField("mic-state", value)[0] == 1;

    public static bool ReadSidetone(ReadOnlySpan<byte> value) => ReadField("mic-state", value)[0] == 1;

    public static bool ReadDnd(ReadOnlySpan<byte> value)
    {
        var state = ReadField("dnd", value)[0];
        return state switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException(
                $"Invalid protocol40 DND state: {state}."),
        };
    }

    public static bool ReadAudioGestureControl(ReadOnlySpan<byte> value)
    {
        var state = ReadField("gesture", value)[0];
        return state switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException(
                $"Invalid Hammerhead gesture-control state: {state}."),
        };
    }

    public static ushort ReadTapSpeed(ReadOnlySpan<byte> value)
    {
        var milliseconds = BinaryPrimitives.ReadUInt16BigEndian(ReadField("tap-speed", value));
        return IsValidTapSpeed(milliseconds)
            ? milliseconds
            : throw new InvalidDataException(
                $"Invalid Hammerhead tap speed: {milliseconds} ms.");
    }

    // The bundle stores EQ levels as sign-magnitude bytes (0x80 | abs(level)).
    public static double DecodeEqBandLevel(byte level) =>
        (level & 0x80) != 0 ? -(level & 0x7F) : level;

    private static ReadOnlySpan<byte> ReadField(string name, ReadOnlySpan<byte> value)
    {
        var (offset, length) = ResponseFields[name];
        if (value.Length < offset + length)
            throw new InvalidDataException($"protocol40 response has {value.Length} data bytes; {offset + length} required for {name}.");
        return value.Slice(offset, length);
    }
}
