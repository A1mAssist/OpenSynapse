using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerRipsawChannel { Mic, Speaker, Hdmi, Pc, PcMic }

public sealed record RazerRipsawHdmiStatus(bool Connected, int Width, int Height, byte FramesPerSecond);

/// <summary>rzDeviceKateT2: report ID is already byte zero; no prefix, checksum or status header.</summary>
public static class RazerRipsawProtocol
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductId = 0x0D03;
    public const int ReportLength = 17;

    private static readonly PackJson Layout = TrustedHidData.Load("razer-ripsaw").Object("timeoutMs", "init", "command", "read",
        "setVolume", "setMute", "writeOffset", "channelOffset", "firmware", "edition", "serialHigh", "serialLow", "hdmi");
    private static readonly HidReportRequest Init = HidReportRequest.Parse(Layout["init"], ReportLength, null, null),
        Command = HidReportRequest.Parse(Layout["command"], ReportLength, null, "u8");
    public static byte ReportId { get; } = Command.Encode()[0];
    internal static readonly HidFeaturePlan Exchange = new(Command.Length, ReportId,
        TimeSpan.FromMilliseconds(Layout["timeoutMs"].Integer(1, 5000)), new(
            $"Ripsaw HD requires a {ReportLength}-byte feature report with ID 0x{ReportId:X2}.",
            "Could not open Ripsaw HD.", "Ripsaw HD feature write failed.", "Ripsaw HD feature read failed.",
            "The Ripsaw HD channel is still occupied by a pending HID call."));
    private static readonly PackJson Read = Layout["read"].Object("volume", "mute", "firmware", "serialHigh", "serialLow", "edition", "hdmi");
    private static readonly byte Volume = Read["volume"].Byte(), Mute = Read["mute"].Byte(), Firmware = Read["firmware"].Byte(),
        SerialHigh = Read["serialHigh"].Byte(), SerialLow = Read["serialLow"].Byte(), Edition = Read["edition"].Byte(),
        Hdmi = Read["hdmi"].Byte(), SetMute = Layout["setMute"].Byte();
    private static readonly string[] Channels = Enum.GetNames<RazerRipsawChannel>();
    private static readonly PackJson VolumeCommands = Layout["setVolume"].Object(Channels);
    private static readonly byte[] SetVolume = Channels.Select(name => VolumeCommands[name].Byte()).ToArray();
    private static readonly int WriteOffset = Layout["writeOffset"].Integer(1, ReportLength - Channels.Length),
        ChannelOffset = Layout["channelOffset"].Integer(1, ReportLength - Channels.Length);
    private static readonly Range FirmwareBytes = Field("firmware"), EditionBytes = Field("edition"),
        HighBytes = Field("serialHigh"), LowBytes = Field("serialLow");
    private static readonly PackJson Video = Layout["hdmi"].Object("connected", "widthLE", "heightLE", "fps");
    private static readonly int Connected = Video["connected"].Integer(1, ReportLength - 1), Width = Video["widthLE"].Integer(1, ReportLength - 2),
        Height = Video["heightLE"].Integer(1, ReportLength - 2), Fps = Video["fps"].Integer(1, ReportLength - 1);

    static RazerRipsawProtocol()
    {
        if (Init.Length != ReportLength || Command.Length != ReportLength || !Command.HasInput || Init.Encode()[0] != ReportId ||
            new[] { Connected, Width, Width + 1, Height, Height + 1, Fps }.Distinct().Count() != 6 ||
            SetVolume.Concat([Volume, Mute, Firmware, SerialHigh, SerialLow, Edition, Hdmi, SetMute]).Distinct().Count() != Channels.Length + 8)
            throw Layout.Error("invalid-ripsaw-layout");
        Layout["command"]["input"]["offset"].Integer(1, WriteOffset - 1);
    }

    private static Range Field(string name)
    {
        var field = Layout[name].Object("offset", "length");
        var start = field["offset"].Integer(1, ReportLength - 1);
        return start..(start + field["length"].Integer(1, ReportLength - start));
    }

    public static byte[] CreateInit() => Init.Encode();
    public static byte[] CreateReadVolume() => Command.Encode(value: Volume);
    public static byte[] CreateReadMute() => Command.Encode(value: Mute);
    public static byte[] CreateReadFirmware() => Command.Encode(value: Firmware);
    public static byte[] CreateReadSerialHigh() => Command.Encode(value: SerialHigh);
    public static byte[] CreateReadSerialLow() => Command.Encode(value: SerialLow);
    public static byte[] CreateReadEdition() => Command.Encode(value: Edition);
    public static byte[] CreateReadHdmiStatus() => Command.Encode(value: Hdmi);

    public static byte[] CreateSetVolume(RazerRipsawChannel channel, byte volume)
    {
        if (!Enum.IsDefined(channel)) throw new ArgumentOutOfRangeException(nameof(channel));
        var report = Command.Encode(value: SetVolume[(int)channel]);
        report[WriteOffset] = volume;
        return report;
    }

    public static byte[] CreateSetMute(ReadOnlySpan<byte> current, RazerRipsawChannel channel, bool muted)
    {
        ValidateResponse(current);
        if (!Enum.IsDefined(channel)) throw new ArgumentOutOfRangeException(nameof(channel));
        var report = Command.Encode(value: SetMute);
        for (var i = 0; i < Channels.Length; i++) report[WriteOffset + i] = (byte)(current[ChannelOffset + i] != 0 ? 1 : 0);
        report[WriteOffset + (int)channel] = (byte)(muted ? 1 : 0);
        return report;
    }

    internal static bool MatchesMuteWrite(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response)
    {
        ValidateResponse(response);
        for (var i = 0; i < Channels.Length; i++)
            if ((request[WriteOffset + i] != 0) != (response[ChannelOffset + i] != 0)) return false;
        return true;
    }

    public static byte[] ReadVolumes(ReadOnlySpan<byte> report)
    {
        ValidateResponse(report);
        return report.Slice(ChannelOffset, Channels.Length).ToArray();
    }

    public static bool[] ReadMutes(ReadOnlySpan<byte> report) =>
        ReadVolumes(report).Select(value => value != 0).ToArray();

    internal static string ReadFirmware(ReadOnlySpan<byte> report) => string.Join(".", report[FirmwareBytes].ToArray());
    internal static string ReadEdition(ReadOnlySpan<byte> report) => string.Join(".", report[EditionBytes].ToArray());

    public static RazerRipsawHdmiStatus ReadHdmiStatus(ReadOnlySpan<byte> report)
    {
        ValidateResponse(report);
        return new(report[Connected] != 0, BinaryPrimitives.ReadUInt16LittleEndian(report[Width..]),
            BinaryPrimitives.ReadUInt16LittleEndian(report[Height..]), report[Fps]);
    }

    public static string ReadSerial(ReadOnlySpan<byte> high, ReadOnlySpan<byte> low)
    {
        ValidateResponse(high);
        ValidateResponse(low);
        return new string(high[HighBytes].ToArray().Concat(low[LowBytes].ToArray())
            .Where(value => value is >= 32 and < 127).Select(value => (char)value).ToArray());
    }

    public static void ValidateResponse(ReadOnlySpan<byte> report)
    {
        // KateT2 accepts successful feature reads without command/status/checksum matching.
        Exchange.Validate(report);
    }
}
