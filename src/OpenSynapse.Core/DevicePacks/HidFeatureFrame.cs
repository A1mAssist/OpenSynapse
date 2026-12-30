namespace OpenSynapse.Core.DevicePacks;

// Fixed envelope for trusted host routes. It neither chooses a route nor owns the HID handle.
internal sealed class HidFeatureFrame
{
    private readonly int _length, _payload, _size, _checksumOffset, _statusOffset;
    private readonly byte[] _successStatuses;
    private readonly HidReportChecksum _checksum, _checksumWithTransaction;
    private readonly int[] _requestFields, _requestZeros;
    private readonly (int, int)[] _commandEcho, _remainingEcho;

    internal int TransactionOffset => _requestFields[0];
    internal int StatusOffset => _statusOffset;
    internal int ChecksumOffset => _checksumOffset;
    internal byte WildcardTransaction { get; }

    internal HidFeatureFrame(PackJson json, int expectedLength, int expectedPayload, int expectedSize)
    {
        json.Object("length", "payloadOffset", "payloadSizeOffset", "checksumOffset", "checksum",
            "checksumWithTransaction", "requestFields", "commandEcho", "remainingPacketsEcho", "requestZeros",
            "statusOffset", "successStatuses", "wildcardTransaction");
        WildcardTransaction = json["wildcardTransaction"].Byte();
        _length = json["length"].Integer(expectedLength, expectedLength);
        _payload = json["payloadOffset"].Integer(expectedPayload, expectedPayload);
        _size = json["payloadSizeOffset"].Integer(expectedSize, expectedSize);
        _checksumOffset = json["checksumOffset"].Integer(_payload + 1, _length - 1);
        _statusOffset = json["statusOffset"].Integer(1, _payload - 1);
        _successStatuses = json["successStatuses"].Array(1, 256).Select(status => status.Byte()).ToArray();
        _checksum = HidReportChecksum.ParseXor(json["checksum"], _checksumOffset);
        _checksumWithTransaction = HidReportChecksum.ParseXor(json["checksumWithTransaction"], _checksumOffset);
        _requestFields = Offsets(json["requestFields"], 4, _payload - 1);
        _requestZeros = Offsets(json["requestZeros"], null, _length - 1);
        if (_requestFields.Intersect(_requestZeros).Any() ||
            _requestZeros.Any(offset => offset >= _payload && offset <= _checksumOffset))
            throw json["requestZeros"].Error("overlap");
        _commandEcho = Echo("commandEcho");
        _remainingEcho = Echo("remainingPacketsEcho");

        (int, int)[] Echo(string name) => Offsets(json[name], null, _payload - 1)
            .Select(offset => (offset, offset)).ToArray();
    }

    internal byte[] Encode(ReadOnlySpan<byte> fields, int declaredSize, ReadOnlySpan<byte> payload, bool allowOverrun)
    {
        var capacity = _checksumOffset - _payload;
        if (fields.Length != _requestFields.Length || (uint)declaredSize > capacity ||
            payload.Length > capacity || (!allowOverrun && payload.Length > declaredSize))
            throw new ArgumentOutOfRangeException(nameof(declaredSize));

        var report = new byte[_length];
        for (var i = 0; i < fields.Length; i++) report[_requestFields[i]] = fields[i];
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
            throw new InvalidDataException("RazerHid response is invalid or unsuccessful.");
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
