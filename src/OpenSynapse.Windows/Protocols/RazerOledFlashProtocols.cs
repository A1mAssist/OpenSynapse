using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerOledFlashStatus : byte
{
    Busy = 1,
    Success = 2,
    Failed = 3,
    Unsupported = 5,
    Unknown = 0xFF,
}

public sealed record RazerOledFlashTransfer(
    byte[] HeaderPacket,
    IReadOnlyList<byte[]> DataPackets,
    byte[] Guid,
    uint Checksum);

/// <summary>
/// BlackWidow V4 Pro 75% (02B3/02B4) OLED flash commands. They use a dedicated
/// 64-byte HID interface; each write prepends report id 0 (65-byte output report).
/// Responses are 64 bytes: [command, status, ...].
/// </summary>
public static class RazerBlackWidowOledFlashProtocol
{
    public const byte ReportId = 0;
    public const int PacketLength = 64;
    public const int OutputReportLength = PacketLength + 1;
    public const int ResponseLength = 64;
    public const int DataPayloadLength = 60;
    public const int AnimationHeaderLength = 512;
    public const int ImageHeaderLength = 64;
    public const byte AnimationHeaderCommand = 0x04;
    public const byte AnimationDataCommand = 0x05;
    public const byte HomeImageHeaderCommand = 0x12;
    public const byte HomeImageDataCommand = 0x13;

    internal static readonly OledFlashWire Wire = new("keyboard");

    public static RazerOledFlashTransfer BuildTransfer(
        RazerOledImageKind kind, int hardwareSlot, ReadOnlySpan<byte> raw,
        ReadOnlySpan<byte> guid, int? frameIntervalMs = null) =>
        Wire.BuildTransfer(kind, hardwareSlot, raw, guid, frameIntervalMs);

    public static RazerOledFlashStatus ParseResponse(ReadOnlySpan<byte> response, byte expectedCommand) =>
        Wire.TryParseResponse(response, expectedCommand, out var status) ? status :
            throw new InvalidDataException($"02B3 OLED flash response did not match command 0x{expectedCommand:X2}.");
}

/// <summary>
/// Kraken V4 Pro wireless receiver (0568) shares the flash format with 02B3, but the
/// chunk size, animation checksum location, report id and reply prefix differ.
/// </summary>
internal static class RazerBillieOledFlashProtocol
{
    internal static readonly OledFlashWire Wire = new("billie");

    internal static RazerOledFlashTransfer BuildTransfer(
        RazerOledImageKind kind, int hardwareSlot, ReadOnlySpan<byte> raw,
        ReadOnlySpan<byte> guid, int? frameIntervalMs = null) =>
        Wire.BuildTransfer(kind, hardwareSlot, raw, guid, frameIntervalMs);

    internal static byte[] WrapReport(ReadOnlySpan<byte> commandPacket) => Wire.WrapReport(commandPacket);

    internal static bool TryParseResponse(ReadOnlySpan<byte> response, byte expectedCommand,
        out RazerOledFlashStatus status) => Wire.TryParseResponse(response, expectedCommand, out status);
}

internal sealed class OledFlashWire
{
    internal readonly record struct Retry(int Attempts, int TimeoutDelayMs, int StatusDelayMs)
    {
        internal static Retry Parse(PackJson plan)
        {
            plan.Object("attempts", "timeoutDelayMs", "statusDelayMs");
            return new(plan["attempts"].Integer(1, 5), plan["timeoutDelayMs"].Integer(1, 1000),
                plan["statusDelayMs"].Integer(1, 1000));
        }
    }

    private static readonly PackJson Layout = RazerOledWire.Flash.Object("packetLength", "responseLength", "commandOffset",
        "data", "header", "animation", "image", "status", "keyboard", "billie", "dataRetry", "verificationReads", "recoveryTimeoutMs");
    internal static readonly Retry DataRetry = Retry.Parse(Layout["dataRetry"]);
    internal static readonly int VerificationReads = Layout["verificationReads"].Integer(1, 4),
        RecoveryTimeoutMs = Layout["recoveryTimeoutMs"].Integer(1, 8000);
    internal Retry HeaderRetry { get; }
    internal int VerificationDelayMs { get; }
    private static readonly PackJson Data = Layout["data"].Object("length", "indexBE", "payload");
    private static readonly PackJson Header = Layout["header"].Object("slot", "frames", "packetsBE", "widthBE", "heightBE");
    private static readonly PackJson Animation = Layout["animation"].Object("header", "data", "length", "frames", "intervalBE", "guid");
    private static readonly PackJson Image = Layout["image"].Object("header", "data", "length", "widthBE", "heightBE", "guid", "checksumBE");
    private static readonly PackJson Status = Layout["status"].Object("busy", "success", "failed", "unsupported");
    private static readonly Dictionary<byte, RazerOledFlashStatus> Statuses = new()
    {
        { Status["busy"].Byte(), RazerOledFlashStatus.Busy },
        { Status["success"].Byte(), RazerOledFlashStatus.Success },
        { Status["failed"].Byte(), RazerOledFlashStatus.Failed },
        { Status["unsupported"].Byte(), RazerOledFlashStatus.Unsupported },
    };
    private static readonly int PacketLength = Layout["packetLength"].Integer(8, 256),
        CommandOffset = Layout["commandOffset"].Integer(0, PacketLength - 1),
        PayloadOffset = Data["payload"].Integer(4, PacketLength - 1),
        LengthOffset = Data["length"].Integer(0, PayloadOffset - 1),
        IndexOffset = Data["indexBE"].Integer(0, PayloadOffset - 2),
        SlotOffset = Header["slot"].Integer(0, PacketLength - 1),
        FramesOffset = Header["frames"].Integer(0, PacketLength - 1),
        PacketsOffset = Header["packetsBE"].Integer(0, PacketLength - 2),
        WidthOffset = Header["widthBE"].Integer(0, PacketLength - 2),
        HeightOffset = Header["heightBE"].Integer(0, PacketLength - 2);
    internal static int OutputReportLength => PacketLength + 1;
    internal static readonly int ResponseLength = Layout["responseLength"].Integer(3, 256);
    private static readonly int AnimationLength = Animation["length"].Integer(8 + RazerOledWire.GuidLength, 1024),
        AnimationFrames = Animation["frames"].Integer(0, AnimationLength - 1),
        IntervalOffset = Animation["intervalBE"].Integer(0, AnimationLength - 2),
        AnimationGuid = Animation["guid"].Integer(0, AnimationLength - RazerOledWire.GuidLength),
        ImageLength = Image["length"].Integer(8 + RazerOledWire.GuidLength, 1024),
        ImageWidth = Image["widthBE"].Integer(0, ImageLength - 2),
        ImageHeight = Image["heightBE"].Integer(0, ImageLength - 2),
        ImageGuid = Image["guid"].Integer(0, ImageLength - RazerOledWire.GuidLength),
        ImageChecksum = Image["checksumBE"].Integer(0, ImageLength - 4);
    private readonly int _chunk, _animationChecksum, _responseCommand, _responseStatus;
    private readonly byte _reportId;
    private readonly bool _requireReportId, _allowPadding;

    internal OledFlashWire(string name)
    {
        var variant = Layout[name].Object("reportId", "chunk", "animationChecksumBE", "responseCommand",
            "responseStatus", "requireReportId", "allowPadding", "headerRetry", "verificationDelayMs");
        HeaderRetry = Retry.Parse(variant["headerRetry"]);
        VerificationDelayMs = variant["verificationDelayMs"].Integer(1, 1000);
        _reportId = variant["reportId"].Byte();
        _chunk = variant["chunk"].Integer(1, PacketLength - PayloadOffset);
        _animationChecksum = variant["animationChecksumBE"].Integer(0, AnimationLength - 4);
        _requireReportId = variant["requireReportId"].Boolean();
        _allowPadding = variant["allowPadding"].Boolean();
        _responseCommand = variant["responseCommand"].Integer(_requireReportId ? 1 : 0, ResponseLength - 1);
        _responseStatus = variant["responseStatus"].Integer(_requireReportId ? 1 : 0, ResponseLength - 1);
        if (_responseStatus == _responseCommand) throw variant.Error("overlapping-response-fields");
        Check(Data, (CommandOffset, 1), (LengthOffset, 1), (IndexOffset, 2), (PayloadOffset, _chunk));
        Check(Header, (CommandOffset, 1), (SlotOffset, 1), (FramesOffset, 1), (PacketsOffset, 2));
        Check(Header, (CommandOffset, 1), (SlotOffset, 1), (WidthOffset, 2), (HeightOffset, 2));
        Check(Animation, (AnimationFrames, 1), (IntervalOffset, 2), (AnimationGuid, RazerOledWire.GuidLength), (_animationChecksum, 4));
        Check(Image, (ImageWidth, 2), (ImageHeight, 2), (ImageGuid, RazerOledWire.GuidLength), (ImageChecksum, 4));

        static void Check(PackJson section, params (int Offset, int Size)[] fields)
        {
            var occupied = new HashSet<int>();
            foreach (var (offset, size) in fields)
                for (var i = offset; i < offset + size; i++)
                    if (!occupied.Add(i)) throw section.Error("overlapping-flash-fields");
        }
    }

    internal RazerOledFlashTransfer BuildTransfer(RazerOledImageKind kind, int hardwareSlot,
        ReadOnlySpan<byte> raw, ReadOnlySpan<byte> guid, int? frameIntervalMs)
    {
        RazerOledImageProtocol.ValidateSlot(kind, hardwareSlot);
        var info = RazerOledImageProtocol.Validate(raw, kind);
        RazerOledImageProtocol.ValidateGuid(guid);
        var animation = kind == RazerOledImageKind.Animation;
        var format = animation ? Animation : Image;
        var headerLength = animation ? AnimationLength : ImageLength;
        var pixels = raw[RazerOledImageProtocol.RawHeaderLength..];
        var stream = new byte[checked(headerLength + pixels.Length)];
        var count = (stream.Length + _chunk - 1) / _chunk;
        if (count > ushort.MaxValue) throw new InvalidOperationException("OLED image requires too many flash packets.");
        var headerPacket = new byte[PacketLength];
        headerPacket[CommandOffset] = format["header"].Byte();
        headerPacket[SlotOffset] = checked((byte)hardwareSlot);
        if (animation)
        {
            var interval = frameIntervalMs ?? throw new ArgumentException(
                "Animation uploads require a frame interval.", nameof(frameIntervalMs));
            if (interval is < RazerOledImageProtocol.MinFrameIntervalMs or > RazerOledImageProtocol.MaxFrameIntervalMs)
                throw new ArgumentOutOfRangeException(nameof(frameIntervalMs), interval, "OLED animation interval must be 30..1000 ms.");
            stream[AnimationFrames] = headerPacket[FramesOffset] = checked((byte)info.FrameCount);
            BinaryPrimitives.WriteUInt16BigEndian(stream.AsSpan(IntervalOffset), checked((ushort)interval));
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(PacketsOffset), checked((ushort)count));
        }
        else
        {
            if (frameIntervalMs is not null)
                throw new ArgumentException("Home screen images do not carry a frame interval.", nameof(frameIntervalMs));
            BinaryPrimitives.WriteUInt16BigEndian(stream.AsSpan(ImageWidth), checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(stream.AsSpan(ImageHeight), checked((ushort)info.Height));
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(WidthOffset), checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(HeightOffset), checked((ushort)info.Height));
        }
        guid.CopyTo(stream.AsSpan(animation ? AnimationGuid : ImageGuid));
        RazerOledImageProtocol.WriteChecksumBigEndian(stream.AsSpan(animation ? _animationChecksum : ImageChecksum), info.Checksum);
        pixels.CopyTo(stream.AsSpan(headerLength));
        var packets = new List<byte[]>(count);
        var command = format["data"].Byte();
        for (var index = 0; index < count; index++)
        {
            var offset = index * _chunk;
            var length = Math.Min(_chunk, stream.Length - offset);
            var packet = new byte[PacketLength];
            packet[CommandOffset] = command;
            packet[LengthOffset] = checked((byte)length);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(IndexOffset), checked((ushort)index));
            stream.AsSpan(offset, length).CopyTo(packet.AsSpan(PayloadOffset));
            packets.Add(packet);
        }
        return new(headerPacket, packets, guid.ToArray(), info.Checksum);
    }

    internal static byte Command(ReadOnlySpan<byte> packet) => packet[CommandOffset];

    internal byte[] WrapReport(ReadOnlySpan<byte> packet)
    {
        if (packet.Length != PacketLength)
            throw new ArgumentException($"OLED flash packet must be {PacketLength} bytes.", nameof(packet));
        var report = new byte[OutputReportLength];
        report[0] = _reportId;
        packet.CopyTo(report.AsSpan(1));
        return report;
    }

    internal bool TryParseResponse(ReadOnlySpan<byte> response, byte expectedCommand, out RazerOledFlashStatus status)
    {
        status = RazerOledFlashStatus.Unknown;
        if (response.Length < ResponseLength || (!_allowPadding && response.Length != ResponseLength) ||
            (_requireReportId && response[0] != _reportId) || response[_responseCommand] != expectedCommand)
            return false;
        status = Statuses.GetValueOrDefault(response[_responseStatus], RazerOledFlashStatus.Unknown);
        return true;
    }
}
