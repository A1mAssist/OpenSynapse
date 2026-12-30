using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerAvnera65Wire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-avnera65").Object("envelope", "timing", "commands", "headers",
        "firmware", "serial", "connected", "battery", "sidetone", "switchWord", "chroma");
    private static readonly PackJson Envelope = Data["envelope"].Object("writeLength", "readLength", "reportId", "sync", "responseSync",
        "syncOffset", "command", "replyLength", "class", "id");
    private static readonly int Output = Envelope["writeLength"].Integer(RazerAvnera65Protocol.WriteLength, RazerAvnera65Protocol.WriteLength),
        Input = Envelope["readLength"].Integer(RazerAvnera65Protocol.ReadLength, RazerAvnera65Protocol.ReadLength);
    internal static readonly byte ReportId = Envelope["reportId"].Byte(), Sync = Envelope["sync"].Byte(), ResponseSync = Envelope["responseSync"].Byte();
    internal static readonly int Start = Envelope["command"].Integer(2, Output - 16), Length = Envelope["replyLength"].Integer(1, Input - Start - 1);
    private static readonly int SyncOffset = Envelope["syncOffset"].Integer(1, Start - 1),
        Class = Envelope["class"].Integer(0, Output - Start - 1), Id = Envelope["id"].Integer(0, Output - Start - 1);
    private static readonly PackJson Timing = Data["timing"].Object("attempts", "reads", "pollMs");
    internal static readonly int Attempts = Timing["attempts"].Integer(1, 10), Reads = Timing["reads"].Integer(1, 10);
    internal static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(Timing["pollMs"].Integer(1, 100));

    private static readonly PackJson Commands = Data["commands"].Object("Firmware", "Serial", "Edition", "DockFirmware", "DockSerial",
        "DockEdition", "LinkStatus", "Battery", "Sidetone", "SetSidetone", "SilenceDetection", "SetSilenceDetection", "Haptics",
        "SetHaptics", "ChromaEffect", "SetChromaEffect", "ChromaBrightness", "SetChromaBrightness", "SetChromaFrame");
    private static readonly Dictionary<string, byte[][]> Steps = Commands.Element.EnumerateObject().ToDictionary(entry => entry.Name,
        entry => Commands[entry.Name].Array(1, 3).Select(item => RazerKrakenWire.Bytes(item, Length + 1, Output - Start)).ToArray());
    private static readonly PackJson Headers = Data["headers"].Object("Firmware", "Serial", "Edition", "DockFirmware", "DockSerial",
        "DockEdition", "LinkStatus", "Battery", "Sidetone", "SilenceDetection", "Haptics", "ChromaEffect", "ChromaBrightness");
    private static readonly Dictionary<string, byte[]> Replies = Headers.Element.EnumerateObject().ToDictionary(entry => entry.Name,
        entry => RazerKrakenWire.Bytes(Headers[entry.Name], Length + 1, Input - Start));
    private static readonly HashSet<(byte, byte)> Lighting = new[] { "ChromaEffect", "ChromaBrightness", "SetChromaFrame" }
        .Select(name => Steps[name].Single()).Select(command => (command[Class], command[Id])).ToHashSet();
    private static readonly PackJson Firmware = Data["firmware"].Object("tag", "start", "length", "nari");
    internal static readonly byte FirmwareTag = Firmware["tag"].Byte(), Connected = Data["connected"].Byte();
    internal static readonly int VersionStart = Firmware["start"].Integer(1, 16), VersionLength = Firmware["length"].Integer(1, 16);
    internal static readonly HashSet<ushort> Nari = RazerKrakenWire.Products(Firmware["nari"]);
    private static readonly PackJson Serial = Data["serial"].Object("start", "length");
    internal static readonly int SerialStart = Serial["start"].Integer(0, Input - 1), SerialLength = Serial["length"].Integer(1, Input - SerialStart);
    private static readonly PackJson Battery = Data["battery"].Object("level", "state", "charging", "power", "chargingMask");
    internal static readonly int Level = Battery["level"].Integer(0, Input - 1), State = Battery["state"].Integer(0, Level),
        Power = Battery["power"].Integer(0, Level);
    internal static readonly byte Charging = Battery["charging"].Byte(), ChargingMask = Battery["chargingMask"].Byte();
    private static readonly PackJson Sidetone = Data["sidetone"].Object("zero", "range", "range0528");
    internal static readonly int Zero = Sidetone["zero"].Byte();
    private static readonly int StandardRange = Sidetone["range"].Integer(1, 255 - Zero), Range0528 = Sidetone["range0528"].Integer(1, 255 - Zero);
    internal static int Range(ushort productId) => productId == 0x0528 ? Range0528 : StandardRange;
    private static readonly PackJson Switch = Data["switchWord"].Object("enabled", "valueLE", "length");
    internal static readonly int WordLength = Switch["length"].Integer(3, 3), Enabled = Switch["enabled"].Integer(0, WordLength - 1),
        Value = Switch["valueLE"].Integer(0, WordLength - 2);
    private static readonly PackJson Chroma = Data["chroma"].Object("length", "effect", "rgb");
    internal static readonly int ColorLength = Chroma["length"].Integer(4, 4), Effect = Chroma["effect"].Integer(0, ColorLength - 1),
        Rgb = Chroma["rgb"].Integer(0, ColorLength - 3);

    static RazerAvnera65Wire()
    {
        if (Enabled == Value || Enabled == Value + 1 || (Effect >= Rgb && Effect < Rgb + 3) || Class == Id)
            throw Data.Error("invalid-avnera-fields");
        foreach (var (name, steps) in Steps)
        {
            var count = name is "Serial" or "Edition" or "DockSerial" or "DockEdition" ? 3 : 1;
            if (steps.Length != count) throw Commands[name].Error("invalid-step-count");
        }
        foreach (var (name, header) in Replies)
        {
            var count = PayloadLength(header);
            if (count < 1 || Start + header.Length + count > Input) throw Headers[name].Error("invalid-reply-length");
        }
    }

    internal static bool IsLighting(ReadOnlySpan<byte> report) => report.Length == Output && Lighting.Contains((report[Start + Class], report[Start + Id]));
    internal static byte[] Header(string name) => Replies[name];
    internal static byte[] Request(string name, ReadOnlySpan<byte> payload = default) => Encode(Steps[name].Single(), payload);
    internal static byte[][] Sequence(string name) => Steps[name].Select(command => Encode(command, [])).ToArray();
    internal static byte[] WithWord(string name, bool enabled, ushort value)
    {
        Span<byte> data = stackalloc byte[WordLength];
        data[Enabled] = enabled ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(data[Value..], value);
        return Request(name, data);
    }

    private static byte[] Encode(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data)
    {
        var report = new byte[Output];
        report[0] = ReportId;
        report[SyncOffset] = Sync;
        command.CopyTo(report.AsSpan(Start));
        data.CopyTo(report.AsSpan(Start + command.Length));
        return report;
    }

    internal static bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> header) =>
        response.Length >= Start + header.Length && response[0] == ReportId &&
        (response[SyncOffset] == Sync || response[SyncOffset] == ResponseSync) && response.Slice(Start, header.Length).SequenceEqual(header);

    private static int PayloadLength(ReadOnlySpan<byte> header) => header[Length] - (header.Length - Length);
    internal static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> header)
    {
        if (!Matches(response, header)) throw new InvalidDataException("AudioAvnera response header did not match the request.");
        var start = Start + header.Length;
        var length = PayloadLength(header);
        if (length < 0 || start + length > response.Length) throw new InvalidDataException("AudioAvnera response length is invalid.");
        return response.Slice(start, length);
    }
}
