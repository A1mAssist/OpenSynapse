using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// The safe 053E HID subset decoded from the AudioMixer bundle. The byte layouts are
/// bundle-aligned; no live 053E hardware was available to verify them.
/// </summary>
public static class RazerMixer053EProtocol
{
    public const ushort ProductId = 0x053E;
    public const byte FeatureReportId = 0x07;
    public const byte StatusReportId = 0x09;
    public const int FeatureReportLength = 64;
    public const int StatusReportLength = 16;
    public const int OutputReportLength = 66;
    public const byte CompanionReportId = 0x03;
    public const int RouteInputCount = 8;
    public const int RouteOutputCount = 4;
    public const int MicEqBandCount = 10;
    public const int MicEqMinLevel = -12;
    public const int MicEqMaxLevel = 12;

    private static readonly PackJson Data = TrustedHidData.Load("razer-mixer-053e").Object(
        "features", "arguments", "regions", "reply", "session", "control", "timing", "output", "status");
    private static readonly PackJson Features = Data["features"].Object("length", "firmware", "serial", "mode", "mute", "brightness", "setBrightness");
    private static readonly int FeatureLength = Features["length"].Integer(FeatureReportLength, FeatureReportLength);
    private static readonly byte[] FirmwareRequest = Header("firmware"), SerialRequest = Header("serial"),
        DeviceModeRequest = Header("mode"), BrightnessRequest = Header("brightness"), ChannelMuteRequest = Header("mute"),
        BrightnessSetRequest = Header("setBrightness");
    private static readonly HidHeaderMatcher Matcher = new(Data["reply"], FirmwareRequest.Length, FirmwareRequest[0], Header);
    private static readonly PackJson Timing = Data["timing"].Object("readbackMs", "readbackAttempts", "frameMs");
    internal static readonly TimeSpan ReadbackDelay = TimeSpan.FromMilliseconds(Timing["readbackMs"].Integer(1, 1000)),
        BrightnessFrameDelay = TimeSpan.FromMilliseconds(Timing["frameMs"].Integer(1, 100));
    internal static readonly int ReadbackAttempts = Timing["readbackAttempts"].Integer(1, 10);
    private static readonly HidFieldLayout Fields = new(Data["arguments"], 1, 1, 1);
    public static readonly byte[] AllLightingRegions = Bytes(Data["regions"], 10);
    private static readonly PackJson Output = Data["output"].Object("connect", "muteOn", "muteOff", "eqOn", "eqOff",
        "eqPrefix", "gainOffset", "negativeBase", "bands");
    private static readonly byte[] ConnectRequest = Bytes(Output["connect"], 5), MicMuteOnCompanion = Bytes(Output["muteOn"], 7),
        MicMuteOffCompanion = Bytes(Output["muteOff"], 7), MicEqOn = Bytes(Output["eqOn"], 9), MicEqOff = Bytes(Output["eqOff"], 9),
        EqPrefix = Bytes(Output["eqPrefix"], 4);
    private static readonly byte[][] Bands = Output["bands"].Array(MicEqBandCount, MicEqBandCount).Select(row => Bytes(row, 4)).ToArray();
    private static readonly int GainOffset = Output["gainOffset"].Integer(5, 6), NegativeBase = Output["negativeBase"].Integer(13, 255);
    private static readonly PackJson Status = Data["status"].Object("buttons", "flags", "sliders", "muteBits", "flagBits");
    private static readonly int Buttons = Status["buttons"].Integer(1, StatusReportLength - 1),
        Flags = Status["flags"].Integer(1, StatusReportLength - 1);
    private static readonly byte[] MuteBits = Bytes(Status["muteBits"], 6), FlagBits = Bytes(Status["flagBits"], 3);
    private static readonly HidFieldLayout Sliders = new(Status["sliders"], 1, 1, 1, 1);

    private static readonly HidAuxiliaryReports Control = new(Data["control"], CreateConnectHandshake());
    internal static readonly HidHeaderRoute Route = new(Data["session"], FeatureLength, FeatureLength,
        Matcher, auxiliary: Control);

    static RazerMixer053EProtocol()
    {
        if (Control.InputId != StatusReportId || Control.InputLength != StatusReportLength ||
            Fields.Length != 12 || Enumerable.Range(0, 3).Any(i => Fields[i] < 9) || Sliders.Length > StatusReportLength ||
            MicMuteOnCompanion[0] != CompanionReportId || MicMuteOffCompanion[0] != CompanionReportId ||
            AllLightingRegions.Contains((byte)0) || AllLightingRegions.Distinct().Count() != AllLightingRegions.Length)
            throw Data.Error("invalid mixer layout");
    }

    private static byte[] Bytes(PackJson field, int count) => field.Array(count, count).Select(value => value.Byte()).ToArray();
    private static byte[] Header(string name)
    {
        var header = Bytes(Features[name], 9);
        if (header[0] != FeatureReportId || header[6] > FeatureReportLength - header.Length) throw Features[name].Error("invalid header");
        return header;
    }

    /// <summary>Bundle-aligned connect handshake: 66-byte output report, report id 4.</summary>
    public static byte[] CreateConnectHandshake() => CreateOutput(ConnectRequest);

    /// <summary>Bundle-aligned Get Firmware request.</summary>
    public static byte[] CreateGetFirmware() => CreateFeature(FirmwareRequest);

    /// <summary>Bundle-aligned Get Serial Number request.</summary>
    public static byte[] CreateGetSerialNumber() => CreateFeature(SerialRequest);

    /// <summary>Bundle-aligned Get Device Mode request.</summary>
    public static byte[] CreateGetDeviceMode() => CreateFeature(DeviceModeRequest);

    /// <summary>Bundle-aligned Get Brightness request.</summary>
    public static byte[] CreateGetBrightness() => CreateGetBrightness(0, 0);

    internal static byte[] CreateGetBrightness(byte profileId, byte regionId)
    {
        var report = CreateFeature(BrightnessRequest);
        report[Fields[0]] = profileId;
        report[Fields[1]] = regionId;
        return report;
    }

    /// <summary>Bundle-aligned channel mute control. Channels 1..4 are faders; 5 is the microphone.</summary>
    public static byte[] CreateSetChannelMute(int channel, bool muted)
    {
        if (channel is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(channel), "053E channel must be 1..5.");
        }

        var report = CreateFeature(ChannelMuteRequest);
        report[Fields[1]] = (byte)channel;
        report[Fields[2]] = muted ? (byte)1 : (byte)0;
        return report;
    }

    /// <summary>
    /// Bundle-aligned brightness set. Region 0 fans out to the ten lighting regions used by
    /// the bundle; any other region produces one frame.
    /// </summary>
    public static IReadOnlyList<byte[]> CreateSetBrightnessFrames(
        byte profileId,
        byte regionId,
        byte brightness)
    {
        if (regionId != 0)
        {
            return [CreateSetBrightnessFrame(profileId, regionId, brightness)];
        }

        var frames = new byte[AllLightingRegions.Length][];
        for (var index = 0; index < AllLightingRegions.Length; index++)
        {
            frames[index] = CreateSetBrightnessFrame(profileId, AllLightingRegions[index], brightness);
        }

        return frames;
    }

    public static byte[] CreateSetBrightnessFrame(byte profileId, byte regionId, byte brightness)
    {
        var report = CreateFeature(BrightnessSetRequest);
        report[Fields[0]] = profileId;
        report[Fields[1]] = regionId;
        report[Fields[2]] = brightness;
        return report;
    }

    /// <summary>
    /// Bundle-aligned seven-byte microphone-mute companion output. The logical frame is
    /// seven bytes; the bundle sends it as a 66-byte output report, so the rest is
    /// zero-filled.
    /// </summary>
    public static byte[] CreateMicMuteCompanion(bool muted) =>
        CreateOutput(muted ? MicMuteOnCompanion : MicMuteOffCompanion);

    /// <summary>
    /// Bundle-aligned native microphone EQ enable frame. The AudioMixer bundle sends
    /// this as a 66-byte HID output report (not a feature report).
    /// </summary>
    public static byte[] CreateSetMicEqEnabled(bool enabled) =>
        CreateOutput(enabled ? MicEqOn : MicEqOff);

    /// <summary>
    /// Bundle-aligned ten-band microphone EQ gain frame. Levels are -12..12 dB.
    /// The bundle encodes negative values as 63 + level + 1 in byte 6 and keeps
    /// each band's fixed zero/non-zero trailer byte (K for zero, P otherwise).
    /// </summary>
    public static byte[] CreateSetMicEqBand(int bandIndex, int level)
    {
        if (bandIndex is < 0 or >= MicEqBandCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bandIndex), "053E microphone EQ band must be 0..9.");
        }

        if (level is < MicEqMinLevel or > MicEqMaxLevel)
        {
            throw new ArgumentOutOfRangeException(
                nameof(level),
                "053E microphone EQ level must be between -12 and 12 dB.");
        }

        var band = Bands[bandIndex];
        var report = CreateOutput(EqPrefix);
        report[4] = band[0];
        report[GainOffset] = (byte)(level < 0 ? NegativeBase + level : level);
        report[7] = band[1];
        report[8] = band[level == 0 ? 2 : 3];
        return report;
    }

    public static bool MatchesFirmwareResponse(ReadOnlySpan<byte> response) =>
        MatchesResponse(response, FirmwareRequest);

    public static bool MatchesSerialNumberResponse(ReadOnlySpan<byte> response) =>
        MatchesResponse(response, SerialRequest);

    public static bool MatchesDeviceModeResponse(ReadOnlySpan<byte> response) =>
        MatchesResponse(response, DeviceModeRequest);

    public static bool MatchesBrightnessResponse(ReadOnlySpan<byte> response) =>
        MatchesResponse(response, BrightnessRequest);

    public static Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        if (!MatchesFirmwareResponse(response) || response.Length <= Math.Max(Fields[0], Fields[1]))
        {
            throw new InvalidDataException("053E firmware response did not match the bundle header.");
        }

        return new Version(response[Fields[0]], response[Fields[1]]);
    }

    public static string ReadSerialNumber(ReadOnlySpan<byte> response)
    {
        if (!MatchesSerialNumberResponse(response) || response.Length < 9)
        {
            throw new InvalidDataException("053E serial response did not match the bundle header.");
        }

        var length = response[6] | (response[7] << 8);
        if (length < 0 || 9 + length > response.Length)
        {
            throw new InvalidDataException("053E serial response length is out of range.");
        }

        var characters = new char[length];
        var count = 0;
        for (var index = 0; index < length; index++)
        {
            var value = response[9 + index];
            if (value is >= 32 and < 127)
            {
                characters[count++] = (char)value;
            }
        }

        return new string(characters, 0, count);
    }

    public static byte ReadDeviceMode(ReadOnlySpan<byte> response)
    {
        if (!MatchesDeviceModeResponse(response) || response.Length <= Fields[0])
        {
            throw new InvalidDataException("053E device-mode response did not match the bundle header.");
        }

        return response[Fields[0]];
    }

    public static byte ReadBrightness(ReadOnlySpan<byte> response)
    {
        if (!MatchesBrightnessResponse(response) || response.Length <= Fields[2])
        {
            throw new InvalidDataException("053E brightness response did not match the bundle header.");
        }

        return response[Fields[2]];
    }

    public static bool TryReadHardwareStatus(
        ReadOnlySpan<byte> report,
        out RazerMixer053EHardwareStatus? status)
    {
        if (report.Length < StatusReportLength || report[0] != StatusReportId)
        {
            status = null;
            return false;
        }

        var buttons = report[Buttons];
        var flags = report[Flags];
        status = new RazerMixer053EHardwareStatus(
            Mute1: (buttons & MuteBits[0]) != 0,
            Mute2: (buttons & MuteBits[1]) != 0,
            Mute3: (buttons & MuteBits[2]) != 0,
            Mute4: (buttons & MuteBits[3]) != 0,
            Beep: (buttons & MuteBits[4]) != 0,
            MicMute: (buttons & MuteBits[5]) != 0,
            PhantomPower48V: (flags & FlagBits[0]) != 0,
            MicJack: (flags & FlagBits[1]) != 0,
            LineIn: (flags & FlagBits[2]) != 0,
            Slider1: report[Sliders[0]],
            Slider2: report[Sliders[1]],
            Slider3: report[Sliders[2]],
            Slider4: report[Sliders[3]]);
        return true;
    }

    private static bool MatchesResponse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Matcher.Matches(response, [], request);

    private static byte[] CreateFeature(ReadOnlySpan<byte> prefix)
    {
        var report = new byte[FeatureLength];
        prefix.CopyTo(report);
        return report;
    }

    private static byte[] CreateOutput(ReadOnlySpan<byte> prefix)
    {
        var report = new byte[OutputReportLength];
        prefix.CopyTo(report);
        return report;
    }
}

public sealed record RazerMixer053EHardwareStatus(
    bool Mute1,
    bool Mute2,
    bool Mute3,
    bool Mute4,
    bool Beep,
    bool MicMute,
    bool PhantomPower48V,
    bool MicJack,
    bool LineIn,
    byte Slider1,
    byte Slider2,
    byte Slider3,
    byte Slider4)
{
    public bool IsMuted(int channel) => channel switch
    {
        1 => Mute1,
        2 => Mute2,
        3 => Mute3,
        4 => Mute4,
        5 => MicMute,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), "053E channel must be 1..5."),
    };
}
