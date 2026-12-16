using System.Buffers.Binary;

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

    public static RazerOledFlashTransfer BuildTransfer(
        RazerOledImageKind kind,
        int hardwareSlot,
        ReadOnlySpan<byte> raw,
        ReadOnlySpan<byte> guid,
        int? frameIntervalMs = null)
    {
        RazerOledImageProtocol.ValidateSlot(kind, hardwareSlot);
        var info = RazerOledImageProtocol.Validate(raw, kind);
        RazerOledImageProtocol.ValidateGuid(guid);

        byte[] stream;
        byte[] headerPacket;
        if (kind == RazerOledImageKind.Animation)
        {
            var interval = frameIntervalMs ?? throw new ArgumentException(
                "Animation uploads require a frame interval.", nameof(frameIntervalMs));
            if (interval is < RazerOledImageProtocol.MinFrameIntervalMs or
                > RazerOledImageProtocol.MaxFrameIntervalMs)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(frameIntervalMs),
                    interval,
                    "OLED animation interval must be 30..1000 ms.");
            }

            var header = new byte[AnimationHeaderLength];
            header[0] = checked((byte)info.FrameCount);
            header[1] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), checked((ushort)interval));
            guid.CopyTo(header.AsSpan(4));
            RazerOledImageProtocol.WriteChecksumBigEndian(header.AsSpan(24), info.Checksum);
            stream = Concat(header, raw[RazerOledImageProtocol.RawHeaderLength..]);
            var packets = (stream.Length + DataPayloadLength - 1) / DataPayloadLength;
            headerPacket = new byte[PacketLength];
            headerPacket[0] = AnimationHeaderCommand;
            headerPacket[1] = 0;
            headerPacket[2] = checked((byte)hardwareSlot);
            headerPacket[3] = checked((byte)info.FrameCount);
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(4), checked((ushort)packets));
        }
        else
        {
            if (frameIntervalMs is not null)
                throw new ArgumentException("Home screen images do not carry a frame interval.", nameof(frameIntervalMs));
            var header = new byte[ImageHeaderLength];
            BinaryPrimitives.WriteUInt16BigEndian(header, checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), checked((ushort)info.Height));
            guid.CopyTo(header.AsSpan(4));
            RazerOledImageProtocol.WriteChecksumBigEndian(header.AsSpan(60), info.Checksum);
            stream = Concat(header, raw[RazerOledImageProtocol.RawHeaderLength..]);
            var packets = (stream.Length + DataPayloadLength - 1) / DataPayloadLength;
            headerPacket = new byte[PacketLength];
            headerPacket[0] = HomeImageHeaderCommand;
            headerPacket[1] = 0;
            headerPacket[2] = checked((byte)hardwareSlot);
            headerPacket[3] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(4), checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(6), checked((ushort)info.Height));
        }

        var dataCommand = kind == RazerOledImageKind.Animation
            ? AnimationDataCommand
            : HomeImageDataCommand;
        var dataPackets = BuildDataPackets(stream, dataCommand, DataPayloadLength, PacketLength);
        return new RazerOledFlashTransfer(headerPacket, dataPackets, guid.ToArray(), info.Checksum);
    }

    public static RazerOledFlashStatus ParseResponse(
        ReadOnlySpan<byte> response,
        byte expectedCommand)
    {
        if (response.Length != ResponseLength)
            throw new InvalidDataException($"02B3 OLED flash response must be {ResponseLength} bytes; got {response.Length}.");
        if (response[0] != expectedCommand)
        {
            throw new InvalidDataException(
                $"02B3 OLED flash response command 0x{response[0]:X2} did not match 0x{expectedCommand:X2}.");
        }
        return response[1] switch
        {
            1 => RazerOledFlashStatus.Busy,
            2 => RazerOledFlashStatus.Success,
            3 => RazerOledFlashStatus.Failed,
            5 => RazerOledFlashStatus.Unsupported,
            _ => RazerOledFlashStatus.Unknown,
        };
    }

    internal static byte[] Concat(ReadOnlySpan<byte> leading, ReadOnlySpan<byte> trailing)
    {
        var result = new byte[checked(leading.Length + trailing.Length)];
        leading.CopyTo(result);
        trailing.CopyTo(result.AsSpan(leading.Length));
        return result;
    }

    internal static IReadOnlyList<byte[]> BuildDataPackets(
        ReadOnlySpan<byte> stream,
        byte command,
        int payloadLength,
        int packetLength)
    {
        if (stream.Length == 0)
            throw new ArgumentException("OLED image stream is empty.", nameof(stream));
        var count = (stream.Length + payloadLength - 1) / payloadLength;
        if (count > ushort.MaxValue)
            throw new InvalidOperationException("OLED image requires too many flash packets.");
        var packets = new List<byte[]>(count);
        for (var index = 0; index < count; index++)
        {
            var offset = index * payloadLength;
            var length = Math.Min(payloadLength, stream.Length - offset);
            var packet = new byte[packetLength];
            packet[0] = command;
            packet[1] = checked((byte)length);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), checked((ushort)index));
            stream.Slice(offset, length).CopyTo(packet.AsSpan(4));
            packets.Add(packet);
        }
        return packets;
    }
}

/// <summary>
/// Kraken V4 Pro wireless receiver (0568) flash commands. Same logical packet layout
/// as 02B3, but writes use report id 10 (65 bytes), 59-byte data chunks, and the
/// animation checksum lives at byte 508 of the 512-byte block. Responses are
/// [report id 10, command, status, ...].
/// </summary>
internal static class RazerBillieOledFlashProtocol
{
    internal const byte ReportId = 0x0A;
    internal const int PacketLength = 64;
    internal const int OutputReportLength = PacketLength + 1;
    internal const int ResponseLength = 64;
    internal const int DataPayloadLength = 59;
    internal const int AnimationHeaderLength = 512;
    internal const int ImageHeaderLength = 64;
    internal const byte AnimationHeaderCommand = 0x04;
    internal const byte AnimationDataCommand = 0x05;
    internal const byte HomeImageHeaderCommand = 0x12;
    internal const byte HomeImageDataCommand = 0x13;

    internal static RazerOledFlashTransfer BuildTransfer(
        RazerOledImageKind kind,
        int hardwareSlot,
        ReadOnlySpan<byte> raw,
        ReadOnlySpan<byte> guid,
        int? frameIntervalMs = null)
    {
        RazerOledImageProtocol.ValidateSlot(kind, hardwareSlot);
        var info = RazerOledImageProtocol.Validate(raw, kind);
        RazerOledImageProtocol.ValidateGuid(guid);

        byte[] stream;
        byte[] headerPacket = new byte[PacketLength];
        if (kind == RazerOledImageKind.Animation)
        {
            var interval = frameIntervalMs ?? throw new ArgumentException(
                "Animation uploads require a frame interval.", nameof(frameIntervalMs));
            if (interval is < RazerOledImageProtocol.MinFrameIntervalMs or
                > RazerOledImageProtocol.MaxFrameIntervalMs)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(frameIntervalMs), interval,
                    "OLED animation interval must be 30..1000 ms.");
            }

            var header = new byte[AnimationHeaderLength];
            header[0] = checked((byte)info.FrameCount);
            header[1] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), checked((ushort)interval));
            guid.CopyTo(header.AsSpan(4));
            RazerOledImageProtocol.WriteChecksumBigEndian(header.AsSpan(508), info.Checksum);
            stream = RazerBlackWidowOledFlashProtocol.Concat(
                header, raw[RazerOledImageProtocol.RawHeaderLength..]);
            var packets = (stream.Length + DataPayloadLength - 1) / DataPayloadLength;
            headerPacket[0] = AnimationHeaderCommand;
            headerPacket[1] = 0;
            headerPacket[2] = checked((byte)hardwareSlot);
            headerPacket[3] = checked((byte)info.FrameCount);
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(4), checked((ushort)packets));
        }
        else
        {
            if (frameIntervalMs is not null)
                throw new ArgumentException("Home screen images do not carry a frame interval.", nameof(frameIntervalMs));
            var header = new byte[ImageHeaderLength];
            BinaryPrimitives.WriteUInt16BigEndian(header, checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), checked((ushort)info.Height));
            guid.CopyTo(header.AsSpan(4));
            RazerOledImageProtocol.WriteChecksumBigEndian(header.AsSpan(60), info.Checksum);
            stream = RazerBlackWidowOledFlashProtocol.Concat(
                header, raw[RazerOledImageProtocol.RawHeaderLength..]);
            var packets = (stream.Length + DataPayloadLength - 1) / DataPayloadLength;
            headerPacket[0] = HomeImageHeaderCommand;
            headerPacket[1] = 0;
            headerPacket[2] = checked((byte)hardwareSlot);
            headerPacket[3] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(4), checked((ushort)info.Width));
            BinaryPrimitives.WriteUInt16BigEndian(headerPacket.AsSpan(6), checked((ushort)info.Height));
        }

        var dataCommand = kind == RazerOledImageKind.Animation
            ? AnimationDataCommand
            : HomeImageDataCommand;
        var dataPackets = RazerBlackWidowOledFlashProtocol.BuildDataPackets(
            stream, dataCommand, DataPayloadLength, PacketLength);
        return new RazerOledFlashTransfer(headerPacket, dataPackets, guid.ToArray(), info.Checksum);
    }

    internal static byte[] WrapReport(ReadOnlySpan<byte> commandPacket)
    {
        if (commandPacket.Length != PacketLength)
            throw new ArgumentException($"Billie OLED flash packet must be {PacketLength} bytes.", nameof(commandPacket));
        var report = new byte[OutputReportLength];
        report[0] = ReportId;
        commandPacket.CopyTo(report.AsSpan(1));
        return report;
    }

    internal static bool TryParseResponse(
        ReadOnlySpan<byte> response,
        byte expectedCommand,
        out RazerOledFlashStatus status)
    {
        status = RazerOledFlashStatus.Unknown;
        if (response.Length < ResponseLength ||
            response[0] != ReportId ||
            response[1] != expectedCommand)
        {
            return false;
        }

        status = response[2] switch
        {
            1 => RazerOledFlashStatus.Busy,
            2 => RazerOledFlashStatus.Success,
            3 => RazerOledFlashStatus.Failed,
            5 => RazerOledFlashStatus.Unsupported,
            _ => RazerOledFlashStatus.Unknown,
        };
        return true;
    }
}
