namespace OpenSynapse.Core.DevicePacks;

// Maps a compact command/size/flags packet onto a fixed-size transport report.
internal sealed class HidPacketEnvelope
{
    private readonly int _payload, _checksumOffset;
    private readonly int[] _header;
    private readonly (int Offset, byte Value)[] _constants;
    private readonly HidReportChecksum _checksum, _alternateChecksum;

    internal HidPacketEnvelope(PackJson json)
    {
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
    }

    internal int Length { get; }
    private byte ReportId { get; }
    internal int PacketHeaderLength => _header.Length;
    internal int Capacity => _checksumOffset - _payload;

    internal byte[] Encode(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < PacketHeaderLength || packet[1] != packet.Length - PacketHeaderLength)
            throw new ArgumentException("Packet length does not match its header.", nameof(packet));
        if (packet[1] > Capacity) throw new ArgumentOutOfRangeException(nameof(packet));
        var frame = new byte[Length];
        frame[0] = ReportId;
        foreach (var (offset, value) in _constants) frame[offset] = value;
        for (var i = 0; i < _header.Length; i++) frame[_header[i]] = packet[i];
        packet[PacketHeaderLength..].CopyTo(frame.AsSpan(_payload));
        frame[_checksumOffset] = _checksum.Calculate(frame);
        return frame;
    }

    internal byte[] Decode(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> expectedHeader, bool allowAlternateChecksum)
    {
        if (frame.Length != Length || frame[0] != ReportId || expectedHeader.Length < 3 ||
            frame[_header[0]] != expectedHeader[0] || frame[_header[1]] != expectedHeader[1] ||
            frame[_header[2]] != expectedHeader[2] || frame[_header[1]] > Capacity ||
            (frame[_checksumOffset] != _checksum.Calculate(frame) &&
                (!allowAlternateChecksum || frame[_checksumOffset] != _alternateChecksum.Calculate(frame))))
            throw new InvalidDataException("The transport response header, length or checksum is invalid.");

        var size = frame[_header[1]];
        var packet = new byte[PacketHeaderLength + size];
        for (var i = 0; i < _header.Length; i++) packet[i] = frame[_header[i]];
        frame.Slice(_payload, size).CopyTo(packet.AsSpan(PacketHeaderLength));
        return packet;
    }

    internal byte[] DecodeReply(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> request)
    {
        if (request.Length != Length) throw new InvalidDataException("The transport request length is invalid.");
        return Decode(frame, [request[_header[0]], request[_header[1]], request[_header[2]]], allowAlternateChecksum: false);
    }
}
