namespace OpenSynapse.Core.DevicePacks;

// Data fixes the wire layout; the caller owns routing and the HID handle.
internal sealed class HidFeatureFrame
{
    private readonly int _length, _payload, _size, _checksumOffset, _statusOffset;
    private readonly byte[] _successStatuses;
    private readonly HidReportChecksum _checksum, _checksumWithTransaction;
    private readonly int[] _requestFields, _requestZeros;
    private readonly (int, int)[] _commandEcho, _remainingEcho;

    internal int Length => _length;
    internal int Capacity => _checksumOffset - _payload;
    internal int PayloadOffset => _payload;
    internal int SizeOffset => _size;
    internal int ClassOffset => _requestFields[2];
    internal int IdOffset => _requestFields[3];
    internal int TransactionOffset => _requestFields[0];
    internal int StatusOffset => _statusOffset;
    internal int ChecksumOffset => _checksumOffset;
    internal byte? WildcardTransaction { get; }

    internal HidFeatureFrame(PackJson json)
    {
        json.Object("length", "payloadOffset", "payloadSizeOffset", "checksumOffset", "checksum",
            "checksumWithTransaction", "requestFields", "commandEcho", "remainingPacketsEcho", "requestZeros",
            "statusOffset", "successStatuses", "wildcardTransaction");
        WildcardTransaction = json.Has("wildcardTransaction") ? json["wildcardTransaction"].Byte() : null;
        _length = json["length"].Integer(8, 1024);
        _payload = json["payloadOffset"].Integer(6, _length - 2);
        _size = json["payloadSizeOffset"].Integer(1, _payload - 1);
        _checksumOffset = json["checksumOffset"].Integer(_payload + 1, _length - 1);
        _statusOffset = json["statusOffset"].Integer(1, _payload - 1);
        _successStatuses = json["successStatuses"].Array(1, 256).Select(status => status.Byte()).ToArray();
        _checksum = HidReportChecksum.ParseXor(json["checksum"], _checksumOffset);
        _checksumWithTransaction = HidReportChecksum.ParseXor(json["checksumWithTransaction"], _checksumOffset);
        _requestFields = Offsets(json["requestFields"], 4, _payload - 1);
        if (_requestFields[1] != _size || _requestFields.Contains(_statusOffset))
            throw json["requestFields"].Error("invalid-header");
        _requestZeros = Offsets(json["requestZeros"], null, _length - 1);
        if (_requestFields.Intersect(_requestZeros).Any() ||
            _requestZeros.Any(offset => offset >= _payload && offset <= _checksumOffset))
            throw json["requestZeros"].Error("overlap");
        _commandEcho = Echo("commandEcho");
        _remainingEcho = json.Has("remainingPacketsEcho") ? Echo("remainingPacketsEcho") : [];
        if (!_commandEcho.Contains((ClassOffset, ClassOffset)) || !_commandEcho.Contains((IdOffset, IdOffset)))
            throw json["commandEcho"].Error("command-required");

        (int, int)[] Echo(string name) => Offsets(json[name], null, _payload - 1)
            .Select(offset => (offset, offset)).ToArray();
    }

    internal byte[] Encode(byte transaction, HidFeatureCommand command, ReadOnlySpan<byte> payload = default, bool allowOverrun = false, byte reportId = 0)
    {
        if (command.Size > Capacity || payload.Length > Capacity || (!allowOverrun && payload.Length > command.Size))
            throw new ArgumentOutOfRangeException(nameof(command));

        var report = new byte[_length];
        report[0] = reportId;
        report[TransactionOffset] = transaction;
        report[_size] = command.Size;
        report[ClassOffset] = command.Class;
        report[IdOffset] = command.Id;
        payload.CopyTo(report.AsSpan(_payload));
        report[_checksumOffset] = Checksum(report);
        return report;
    }

    internal bool ValidPreparedRequest(ReadOnlySpan<byte> report)
    {
        if (report.Length != _length || report[_size] > _checksumOffset - _payload || !ValidChecksum(report))
            return false;
        foreach (var offset in _requestZeros)
            if (report[offset] != 0) return false;
        return true;
    }

    internal byte Checksum(ReadOnlySpan<byte> report, bool withTransaction = false) =>
        (withTransaction ? _checksumWithTransaction : _checksum).Calculate(report);

    internal bool ValidChecksum(ReadOnlySpan<byte> report, bool withTransaction = false) =>
        report.Length == _length && report[_checksumOffset] == Checksum(report, withTransaction);

    internal bool AcceptsStatus(byte status) => _successStatuses.AsSpan().Contains(status);

    internal bool AcceptsStatus(ReadOnlySpan<byte> report) =>
        report.Length == _length && AcceptsStatus(report[_statusOffset]);

    internal ReadOnlySpan<byte> ReadPayload(ReadOnlySpan<byte> report, int minimumLength, bool fullCapacity)
    {
        var capacity = _checksumOffset - _payload;
        if (!AcceptsStatus(report) || report[_size] < minimumLength || report[_size] > capacity ||
            !(ValidChecksum(report) || ValidChecksum(report, withTransaction: true)))
            throw new InvalidDataException("HID response is invalid or unsuccessful.");
        return report.Slice(_payload, fullCapacity ? capacity : report[_size]);
    }

    internal bool MatchesTransaction(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response, bool ignoreRemaining) =>
        MatchesEcho(request, response, ignoreRemaining) &&
        (request[TransactionOffset] == WildcardTransaction || response[TransactionOffset] == request[TransactionOffset]);

    internal bool MatchesEcho(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response, bool ignoreRemaining) =>
        request.Length == _length && response.Length == _length &&
        HidReportExchange.MismatchedEcho(response, request, _commandEcho) is null &&
        (ignoreRemaining || HidReportExchange.MismatchedEcho(response, request, _remainingEcho) is null);

    private static int[] Offsets(PackJson json, int? count, int max)
    {
        var offsets = json.Array(count ?? 1, count ?? max).Select(value => value.Integer(1, max)).ToArray();
        if (offsets.Distinct().Count() != offsets.Length) throw json.Error("overlap");
        return offsets;
    }
}
