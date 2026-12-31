using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerOledWire
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-oled")
        .Object("class", "commands", "replies", "billie", "layla", "image", "flash");
    internal static readonly byte Class = Definition["class"].Byte();
    private static readonly PackJson Commands = Definition["commands"];
    private static readonly Dictionary<string, Command> Table = Commands.Element.EnumerateObject()
        .ToDictionary(entry => entry.Name, entry => new Command(Commands[entry.Name]));
    private static readonly Dictionary<byte, string> Names = Table.ToDictionary(entry => entry.Value.Id, entry => entry.Key);
    internal static readonly PackJson Flash = Definition["flash"];
    internal static readonly PackJson Image = Definition["image"].Object("rawHeader", "animationType", "imageType",
        "animationSlotOffset", "animationSlots", "imageSlots", "guidLength");
    internal static readonly byte AnimationType = Image["animationType"].Byte(), ImageType = Image["imageType"].Byte();
    internal static readonly int AnimationSlots = Image["animationSlots"].Integer(1, 80),
        ImageSlots = Image["imageSlots"].Integer(1, 80),
        AnimationOffset = Image["animationSlotOffset"].Integer(0, 256 - AnimationSlots),
        GuidLength = Image["guidLength"].Integer(1, Size("GetImageGuid") - 2);
    private static readonly PackJson Reply = Definition["replies"].Object("activeItem", "screensaver", "chroma",
        "dial", "dialProfile", "dialFlags", "imageType", "imageIndex", "guid", "valid", "checksumBE", "fpsIndex", "fps");
    internal static readonly int ActiveItem = Reply["activeItem"].Integer(0, Size("GetHomeScreenActiveItem") - 1);
    internal static readonly int[] Screensaver = Indices("screensaver", "GetScreensaver"),
        Chroma = Indices("chroma", "GetChromaBrightnessStatus"), Dial = Indices("dial", "GetCommandDialActiveMode");
    internal static readonly int DialProfile = Reply["dialProfile"].Integer(0, Size("GetCommandDialModeState") - 1),
        DialFlags = Reply["dialFlags"].Integer(1, Size("GetCommandDialModeState") - RazerKnobProtocol.ModeStateFlagCount);
    private static readonly int TypeOffset = Reply["imageType"].Integer(0, 1), IndexOffset = Reply["imageIndex"].Integer(0, 1),
        GuidOffset = Reply["guid"].Integer(0, Size("GetImageGuid") - GuidLength),
        ValidOffset = Reply["valid"].Integer(0, Size("GetImageChecksum") - 1),
        ChecksumOffset = Reply["checksumBE"].Integer(0, Size("GetImageChecksum") - 4),
        FpsIndex = Reply["fpsIndex"].Integer(0, Size("GetAnimationFps") - 1),
        Fps = Reply["fps"].Integer(0, Size("GetAnimationFps") - 1);

    internal static byte Id(string key) => Table[key].Id;
    internal static byte Size(string key) => Table[key].Size;
    internal static string? Name(byte command) => Names.GetValueOrDefault(command);
    internal static byte Layla(string key) => Definition["layla"][key].Byte();
    internal static byte HomeSize(byte type) => Table["GetHomeScreenParameter"].Length(type);

    private static int[] Indices(string name, string key)
    {
        var size = Size(key);
        var values = Reply[name].Array(size, size).Select(value => value.Integer(0, size - 1)).ToArray();
        if (values.Distinct().Count() != size) throw Reply[name].Error("overlap");
        return values;
    }

    private sealed class Command
    {
        internal readonly byte Id, Size;
        private readonly byte? _systemSize;
        private readonly int[]? _fields;

        internal Command(PackJson json)
        {
            json.Object("id", "size", "systemSize", "fields");
            Id = json["id"].Byte();
            Size = (byte)json["size"].Integer(1, 80);
            if (json.Has("systemSize")) _systemSize = (byte)json["systemSize"].Integer(Size, 80);
            if (json.Has("fields"))
                _fields = json["fields"].Array(1, Size).Select(item => item.Integer(0, Size - 1)).ToArray();
        }

        internal byte Length(byte type) => type == RazerOledProfileCodec.SystemInfo ? _systemSize ?? Size : Size;

        internal byte[] Encode(byte transaction, ReadOnlySpan<byte> payload)
        {
            var size = _systemSize.HasValue ? Length(payload[0]) : Size;
            if (payload.Length > size) throw new ArgumentOutOfRangeException(nameof(payload));
            if (_fields is null) return RazerFeatureReport.CreateRequest(transaction, size, Class, Id, payload);
            Span<byte> bytes = stackalloc byte[_fields.Length];
            MapFields(payload, bytes);
            return RazerFeatureReport.CreateRequest(transaction, size, Class, Id, bytes);
        }

        internal void MapFields(ReadOnlySpan<byte> payload, Span<byte> bytes)
        {
            if (_fields is null || _fields.Length != bytes.Length) throw new InvalidDataException("Unexpected OLED field count.");
            for (var index = 0; index < bytes.Length; index++) bytes[index] = payload[_fields[index]];
        }
    }

    internal static byte[] Fields(string command, params ReadOnlySpan<byte> values)
    {
        var bytes = new byte[Size(command)];
        Table[command].MapFields(values, bytes);
        return bytes;
    }

    internal static byte[] Create(byte transaction, string command, params ReadOnlySpan<byte> payload) =>
        Table[command].Encode(transaction, payload);

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        request.Length == RazerFeatureReport.Length && response.Length == RazerFeatureReport.Length &&
        RazerFeatureReport.IsAcceptedStatus(response[1]) && response[RazerFeatureReport.CommandClassOffset] == Class &&
        response[RazerFeatureReport.CommandIdOffset] == request[RazerFeatureReport.CommandIdOffset];

    internal static RazerOledImageIdentity ReadIdentity(ReadOnlySpan<byte> data)
    {
        var (type, index) = ReadSlot(data, Size("GetImageGuid"));
        return new(type, index, data.Slice(GuidOffset, GuidLength).ToArray());
    }

    internal static RazerOledImageChecksum ReadChecksum(ReadOnlySpan<byte> data)
    {
        var (type, index) = ReadSlot(data, Size("GetImageChecksum"));
        return new(type, index, data[ValidOffset] != 0, BinaryPrimitives.ReadUInt32BigEndian(data[ChecksumOffset..]));
    }

    private static (byte Type, byte Index) ReadSlot(ReadOnlySpan<byte> data, int minimum)
    {
        if (data.Length < minimum) throw new InvalidDataException($"OLED response requires {minimum} bytes.");
        var type = data[TypeOffset];
        var index = data[IndexOffset];
        if (!(type == AnimationType && index < AnimationSlots + AnimationOffset || type == ImageType && index < ImageSlots))
            throw new InvalidDataException($"OLED image has invalid type/index 0x{type:X2}/{index}.");
        return (type, index);
    }

    internal static RazerOledAnimationFps ReadFps(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size("GetAnimationFps") || data[FpsIndex] >= AnimationSlots + AnimationOffset)
            throw new InvalidDataException("OLED animation FPS reply is truncated or out of range.");
        return new(data[FpsIndex], data[Fps]);
    }

    // Billie receives an unchecksummed, variable-size payload. Its last byte is reserved only on writes.
    internal static class Billie
    {
        private static readonly PackJson Frame = Definition["billie"].Object("length", "reportId", "transaction",
            "statusOffset", "transactionOffset", "lengthOffset", "classOffset", "commandOffset", "payloadOffset",
            "requestTrailer", "dialStateCount");
        internal static readonly int Length = Frame["length"].Integer(8, 256);
        internal static readonly byte ReportId = Frame["reportId"].Byte(), Transaction = Frame["transaction"].Byte();
        private static readonly int Payload = Frame["payloadOffset"].Integer(6, Length - 1),
            Trailer = Frame["requestTrailer"].Integer(0, Length - Payload - 1),
            Status = Frame["statusOffset"].Integer(1, Payload - 1), Tx = Frame["transactionOffset"].Integer(1, Payload - 1),
            SizeField = Frame["lengthOffset"].Integer(1, Payload - 1), ClassField = Frame["classOffset"].Integer(1, Payload - 1),
            CommandField = Frame["commandOffset"].Integer(1, Payload - 1);
        internal static readonly int DialStateCount = Frame["dialStateCount"].Integer(1, Length - Payload - Trailer);

        static Billie()
        {
            if (new[] { Status, Tx, SizeField, ClassField, CommandField }.Distinct().Count() != 5)
                throw Frame.Error("overlapping-header-fields");
        }

        internal static byte[] Create(byte command, ReadOnlySpan<byte> payload)
        {
            if (payload.Length > Length - Payload - Trailer) throw new ArgumentException("OLED payload exceeds the Billie report.");
            var report = new byte[Length];
            report[0] = ReportId;
            report[Tx] = Transaction;
            report[SizeField] = checked((byte)payload.Length);
            report[ClassField] = Class;
            report[CommandField] = command;
            payload.CopyTo(report.AsSpan(Payload));
            return report;
        }

        internal static bool TryRead(ReadOnlySpan<byte> report, byte expectedCommand, out byte status, out byte[] data)
        {
            status = 0;
            data = [];
            if (report.Length < Length || report[0] != ReportId || report[Tx] != Transaction ||
                report[ClassField] != Class || report[CommandField] != expectedCommand || report[SizeField] > Length - Payload)
                return false;
            status = report[Status];
            data = report.Slice(Payload, report[SizeField]).ToArray();
            return true;
        }
    }
}
