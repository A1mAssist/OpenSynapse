using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

// An echoed, rotating transaction precedes a byte- or word-sized payload. Only the host can send it.
internal sealed class HidSizedFrame
{
    private readonly int _status, _transaction, _packetSize, _checksumOffset;
    private readonly int? _mirror;
    private readonly HashSet<(byte Class, byte Id)> _mirrorCommands = [];
    private readonly byte _success, _counterMask, _getterMask;
    private readonly bool _wide, _padded, _verifyReply, _retryMalformed;
    private readonly HashSet<byte>? _retryStatuses;
    private readonly HidReportChecksum _checksum;
    private readonly (int, int)[] _echo;

    internal int Length { get; }
    internal byte ReportId { get; }
    internal int CommandClassOffset { get; }
    internal int CommandIdOffset { get; }
    internal int PayloadOffset { get; }
    internal int Capacity => Math.Min(_wide ? ushort.MaxValue : byte.MaxValue, _checksumOffset - PayloadOffset);

    internal HidSizedFrame(PackJson json)
    {
        json.Object("length", "reportId", "statusOffset", "successStatus", "transactionOffset", "commandClassOffset",
            "commandIdOffset", "payloadOffset", "dataSizeOffset", "packetSizeOffset", "checksumOffset", "checksum",
            "mirrorCommands", "sizeType", "counterMask", "getterMask", "echo", "padded", "verifyReply", "retryStatuses", "retryMalformed");
        Length = json["length"].Integer(8, 1024);
        ReportId = json["reportId"].Byte();
        PayloadOffset = json["payloadOffset"].Integer(6, Length - 2);
        _checksumOffset = json["checksumOffset"].Integer(PayloadOffset + 1, Length - 1);
        var checksum = json["checksum"].Object("start", "algorithm");
        _checksum = new(checksum["algorithm"].Text() switch
        {
            "xor8" => true, "sum8" => false, _ => throw checksum.Error("unsupported-checksum"),
        }, checksum["start"].Integer(1, PayloadOffset), _checksumOffset);
        var occupied = new HashSet<int> { 0 };
        _status = Field("statusOffset");
        _success = json["successStatus"].Byte();
        _transaction = Field("transactionOffset");
        _counterMask = (byte)json["counterMask"].Integer(1, byte.MaxValue);
        if (_transaction >= _checksum.Start || (_counterMask & (_counterMask + 1)) != 0)
            throw json.Error("invalid-transaction-field");
        CommandClassOffset = Field("commandClassOffset");
        CommandIdOffset = Field("commandIdOffset");
        _getterMask = (byte)json["getterMask"].Integer(1, byte.MaxValue);
        _wide = json["sizeType"].Text() switch
        {
            "u8" => false, "u16be" => true, _ => throw json["sizeType"].Error("unsupported-value"),
        };
        _packetSize = Field("packetSizeOffset", _wide ? 2 : 1);
        if (json.Has("dataSizeOffset") || json.Has("mirrorCommands"))
        {
            _mirror = Field("dataSizeOffset", _wide ? 2 : 1);
            foreach (var row in json["mirrorCommands"].Array(1, 64))
            {
                var pair = row.Array(2, 2);
                if (!_mirrorCommands.Add((pair[0].Byte(), pair[1].Byte()))) throw row.Error("duplicate-command");
            }
        }
        _echo = json["echo"].Array(4, PayloadOffset).Select(x => x.Integer(0, PayloadOffset - 1)).Select(x => (x, x)).ToArray();
        if (_echo.Distinct().Count() != _echo.Length || _echo.Contains((_status, _status)) ||
            new[] { 0, _transaction, CommandClassOffset, CommandIdOffset }.Any(i => !_echo.Contains((i, i))))
            throw json["echo"].Error("invalid-echo-offsets");
        _padded = json["padded"].Boolean();
        _verifyReply = json["verifyReply"].Boolean();
        _retryMalformed = json["retryMalformed"].Boolean();
        var retry = json["retryStatuses"];
        if (retry.Element.ValueKind == System.Text.Json.JsonValueKind.String) retry.Require("non-success");
        else
        {
            _retryStatuses = [];
            foreach (var item in retry.Array(0, 255))
            {
                var value = item.Byte();
                if (value == _success || !_retryStatuses.Add(value)) throw item.Error("invalid-retry-status");
            }
        }

        int Field(string name, int width = 1)
        {
            var offset = json[name].Integer(1, PayloadOffset - width);
            for (var i = 0; i < width; i++)
                if (!occupied.Add(offset + i)) throw json[name].Error("overlap");
            return offset;
        }
    }

    internal byte[] Encode(byte transaction, HidFeatureCommand command, ReadOnlySpan<byte> payload)
    {
        var mirrorLength = _mirrorCommands.Contains((command.Class, command.Id));
        var size = mirrorLength ? payload.Length : command.Size;
        if (size > Capacity || payload.Length > size) throw new ArgumentOutOfRangeException(nameof(payload));
        var frame = new byte[Length];
        frame[0] = ReportId;
        frame[_transaction] = transaction;
        frame[CommandClassOffset] = command.Class;
        frame[CommandIdOffset] = command.Id;
        WriteSize(_packetSize);
        if (mirrorLength) WriteSize(_mirror!.Value);
        payload.CopyTo(frame.AsSpan(PayloadOffset));
        frame[_checksumOffset] = _checksum.Calculate(frame);
        return frame;

        void WriteSize(int offset)
        {
            if (_wide) BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset), (ushort)size);
            else frame[offset] = checked((byte)size);
        }
    }

    internal bool IsGetter(byte command) => (command & _getterMask) != 0;
    internal bool AcceptsBank(byte bank) => (bank & _counterMask) == 0;
    internal byte[] NextRequest(byte[] report, byte? bank, ref byte counter)
    {
        if (report.Length != Length || report[0] != ReportId || Size(report) > Capacity ||
            report[_checksumOffset] != _checksum.Calculate(report))
            throw new ArgumentException("Invalid Feature report header, size or checksum.", nameof(report));
        byte[] request = [.. report];
        counter = (byte)(counter % _counterMask + 1);
        request[_transaction] = (byte)(((bank ?? request[_transaction]) & ~_counterMask) | counter);
        return request;
    }

    internal int Size(ReadOnlySpan<byte> report) => _wide
        ? BinaryPrimitives.ReadUInt16BigEndian(report[_packetSize..]) : report[_packetSize];

    internal bool TryReadPayload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, out byte[] payload)
    {
        payload = [];
        if (response.Length < Length || !_padded && response.Length != Length || request.Length < PayloadOffset ||
            request[0] != ReportId || HidReportExchange.MismatchedEcho(response, request, _echo) is not null) return false;
        var status = response[_status];
        if (status != _success && (_retryStatuses is null || _retryStatuses.Contains(status))) return false;
        var size = Size(response);
        if (size > Capacity || _verifyReply && response[_checksumOffset] != _checksum.Calculate(response))
        {
            if (_retryMalformed) return false;
            throw new InvalidDataException("Invalid HID response length or checksum.");
        }
        if (status != _success) throw new InvalidOperationException($"HID command failed: status 0x{status:X2}.");
        payload = response.Slice(PayloadOffset, size).ToArray();
        return true;
    }

    internal byte[]? Extract(byte[] request, byte[] response, byte[] selectors)
    {
        if (!TryReadPayload(response, request, out var payload)) return null;
        if (!IsGetter(request[CommandIdOffset]) || selectors.Length == 0) return payload;
        if (!payload.AsSpan().StartsWith(selectors)) throw new InvalidDataException("HID response selector mismatch.");
        return payload[selectors.Length..];
    }
}
