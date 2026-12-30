using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

// Trusted envelopes with a big-endian packet length and optional mirrored data length.
internal sealed class HidSizedFrame
{
    private readonly int _payload, _status, _commandClass, _commandId, _dataSize, _packetSize, _checksumOffset;
    private readonly byte _success;
    private readonly HidReportChecksum _checksum;
    private readonly (int, int)[] _echo;

    internal int Length { get; }
    internal byte ReportId { get; }
    internal int TransactionOffset { get; }
    internal int Capacity => _checksumOffset - _payload;

    internal HidSizedFrame(PackJson json)
    {
        json.Object("length", "reportId", "statusOffset", "successStatus", "transactionOffset", "commandClassOffset",
            "commandIdOffset", "payloadOffset", "dataSizeOffset", "packetSizeOffset", "checksumOffset", "checksum");
        Length = json["length"].Integer(10, 1024);
        ReportId = json["reportId"].Byte();
        _payload = json["payloadOffset"].Integer(9, Length - 2);
        _checksumOffset = json["checksumOffset"].Integer(_payload + 1, Length - 1);
        _checksum = HidReportChecksum.ParseXor(json["checksum"], _checksumOffset);
        var occupied = new HashSet<int> { 0 };
        _status = Field("statusOffset");
        _success = json["successStatus"].Byte();
        TransactionOffset = Field("transactionOffset");
        if (TransactionOffset >= _checksum.Start)
            throw json["transactionOffset"].Error("transaction is rotated after encoding and must be outside the checksum");
        _commandClass = Field("commandClassOffset");
        _commandId = Field("commandIdOffset");
        _packetSize = Field("packetSizeOffset", 2);
        _dataSize = Field("dataSizeOffset", 2);
        _echo = [(0, 0), (TransactionOffset, TransactionOffset), (_commandClass, _commandClass), (_commandId, _commandId)];

        int Field(string name, int width = 1)
        {
            var offset = json[name].Integer(1, _payload - width);
            for (var i = 0; i < width; i++)
                if (!occupied.Add(offset + i)) throw json[name].Error("overlap");
            return offset;
        }
    }

    internal byte[] Encode(byte transaction, HidFeatureCommand command, ReadOnlySpan<byte> payload, bool mirrorLength)
    {
        if (payload.Length > Capacity) throw new ArgumentOutOfRangeException(nameof(payload));
        var frame = new byte[Length];
        frame[0] = ReportId;
        frame[TransactionOffset] = transaction;
        frame[_commandClass] = command.Class;
        frame[_commandId] = command.Id;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_packetSize), mirrorLength ? (ushort)payload.Length : command.Size);
        if (mirrorLength) BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_dataSize), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(_payload));
        frame[_checksumOffset] = _checksum.Calculate(frame);
        return frame;
    }

    internal bool IsRead(ReadOnlySpan<byte> request) => (request[_commandId] & 0x80) != 0;

    internal bool TryReadPayload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, out byte[] payload)
    {
        payload = [];
        if (response.Length < Length || request.Length < _payload || response[_status] != _success ||
            HidReportExchange.MismatchedEcho(response, request, _echo) is not null) return false;
        var size = BinaryPrimitives.ReadUInt16BigEndian(response[_packetSize..]);
        if (size > Capacity || response[_checksumOffset] != _checksum.Calculate(response)) return false;
        payload = response.Slice(_payload, size).ToArray();
        return true;
    }
}
