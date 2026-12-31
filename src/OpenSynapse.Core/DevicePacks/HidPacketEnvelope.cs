namespace OpenSynapse.Core.DevicePacks;

// Maps a compact command/size/flags packet onto a fixed-size transport report.
internal sealed class HidPacketEnvelope
{
    internal readonly record struct Command(byte Id, byte Size);
    private readonly int _payload, _checksumOffset;
    private readonly byte _readFlag, _writeFlag;
    private readonly PackJson _commands;
    private readonly int[] _header;
    private readonly (int Offset, byte Value)[] _constants;
    private readonly HidReportChecksum _checksum, _alternateChecksum;

    internal HidPacketEnvelope(PackJson definition)
    {
        definition.Object("readFlag", "writeFlag", "frame", "commands", "readReply", "controlReply");
        _readFlag = definition["readFlag"].Byte();
        _writeFlag = definition["writeFlag"].Byte();
        if (_readFlag == _writeFlag) throw definition.Error("ambiguous-direction");
        _commands = definition["commands"];
        var json = definition["frame"];
        json.Object("length", "reportId", "payloadOffset", "packetHeaderOffsets", "constants", "checksumOffset", "checksum", "alternateChecksum");
        Length = json["length"].Integer(6, 1024);
        ReportId = json["reportId"].Byte();
        _payload = json["payloadOffset"].Integer(4, Length - 2);
        _checksumOffset = json["checksumOffset"].Integer(_payload + 1, Math.Min(Length - 1, _payload + byte.MaxValue));
        _header = json["packetHeaderOffsets"].Array(3, _payload - 1).Select(x => x.Integer(1, _payload - 1)).ToArray();
        _constants = json["constants"].Array(1, Length).Select(x =>
        {
            x.Object("offset", "value");
            return (x["offset"].Integer(1, Length - 1), x["value"].Byte());
        }).ToArray();
        if (_header.Concat(_constants.Select(x => x.Offset)).Distinct().Count() != _header.Length + _constants.Length ||
            _constants.Any(x => x.Offset >= _payload && x.Offset <= _checksumOffset))
            throw json.Error("overlapping frame fields");
        _checksum = HidReportChecksum.ParseXor(json["checksum"], _checksumOffset);
        _alternateChecksum = HidReportChecksum.ParseXor(json["alternateChecksum"], _checksumOffset);
        _readReply = new(definition["readReply"], _payload);
        _controlReply = new(definition["controlReply"], _payload);
    }

    internal int Length { get; }
    private byte ReportId { get; }
    private int PacketHeaderLength => _header.Length;
    private int Capacity => _checksumOffset - _payload;
    private readonly Reply _readReply, _controlReply;

    private sealed class Reply
    {
        private readonly (int Offset, byte[] Values)[] _fields;
        internal bool AlternateChecksum { get; }

        internal Reply(PackJson data, int header)
        {
            data.Object("fields", "alternateChecksum");
            AlternateChecksum = data["alternateChecksum"].Boolean();
            _fields = data["fields"].Array(1, header - 1).Select(field =>
            {
                field.Object("offset", "values");
                return (field["offset"].Integer(1, header - 1), field["values"].Array(1, 256).Select(v => v.Byte()).ToArray());
            }).ToArray();
        }

        internal void Validate(ReadOnlySpan<byte> frame)
        {
            foreach (var (offset, values) in _fields)
                if (!values.AsSpan().Contains(frame[offset])) throw new InvalidDataException("Invalid transport reply header.");
        }
    }

    internal Command Bind(string key)
    {
        var command = _commands[key].Object("id", "size");
        return new(command["id"].Byte(), (byte)command["size"].Integer(1, Capacity));
    }

    // Logical packets keep a canonical command/size/flags header; _header maps it to wire offsets.
    private byte[] Packet(Command command, byte flag, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[PacketHeaderLength + command.Size];
        packet[0] = command.Id;
        packet[1] = command.Size;
        packet[2] = flag;
        payload.CopyTo(packet.AsSpan(PacketHeaderLength));
        return packet;
    }

    internal byte[] ReadPacket(Command command, ReadOnlySpan<byte> selector = default) => Packet(command, _readFlag, selector);

    internal ReadOnlySpan<byte> ReadPayload(ReadOnlySpan<byte> packet, Command command)
    {
        if (packet.Length != PacketHeaderLength + command.Size || packet[0] != command.Id ||
            packet[1] != command.Size || packet[2] != _readFlag)
            throw new InvalidDataException("Invalid packet header or length.");
        return packet[PacketHeaderLength..];
    }

    internal byte[] EncodeWrite(Command command, ReadOnlySpan<byte> payload) => Encode(Packet(command, _writeFlag, payload));

    private void RequireRead(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < PacketHeaderLength || packet[1] != packet.Length - PacketHeaderLength || packet[2] != _readFlag)
            throw new ArgumentException("Expected a read packet with a matching length.", nameof(packet));
    }

    internal byte[] EncodeRead(ReadOnlySpan<byte> packet)
    {
        RequireRead(packet);
        return Encode(packet);
    }

    internal byte[] DecodeRead(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> requestPacket)
    {
        RequireRead(requestPacket);
        return Decode(frame, requestPacket, _readReply);
    }

    private byte[] Encode(ReadOnlySpan<byte> packet)
    {
        if (packet[1] > Capacity) throw new ArgumentOutOfRangeException(nameof(packet));
        var frame = new byte[Length];
        frame[0] = ReportId;
        foreach (var (offset, value) in _constants) frame[offset] = value;
        for (var i = 0; i < _header.Length; i++) frame[_header[i]] = packet[i];
        packet[PacketHeaderLength..].CopyTo(frame.AsSpan(_payload));
        frame[_checksumOffset] = _checksum.Calculate(frame);
        return frame;
    }

    private byte[] Decode(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> expectedHeader, Reply reply)
    {
        if (frame.Length != Length || frame[0] != ReportId || expectedHeader.Length < 3 ||
            frame[_header[0]] != expectedHeader[0] || frame[_header[1]] != expectedHeader[1] ||
            frame[_header[2]] != expectedHeader[2] || frame[_header[1]] > Capacity ||
            (frame[_checksumOffset] != _checksum.Calculate(frame) &&
                (!reply.AlternateChecksum || frame[_checksumOffset] != _alternateChecksum.Calculate(frame))))
            throw new InvalidDataException("The transport response header, length or checksum is invalid.");

        reply.Validate(frame);
        var size = frame[_header[1]];
        var packet = new byte[PacketHeaderLength + size];
        for (var i = 0; i < _header.Length; i++) packet[i] = frame[_header[i]];
        frame.Slice(_payload, size).CopyTo(packet.AsSpan(PacketHeaderLength));
        return packet;
    }

    internal byte[] DecodeReply(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> request)
    {
        if (request.Length != Length) throw new InvalidDataException("The transport request length is invalid.");
        return Decode(frame, [request[_header[0]], request[_header[1]], request[_header[2]]], _controlReply);
    }
}
