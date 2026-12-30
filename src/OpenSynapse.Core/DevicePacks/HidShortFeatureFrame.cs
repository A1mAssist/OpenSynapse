namespace OpenSynapse.Core.DevicePacks;

// A compact feature report shares a source report's header and payload prefix.
// Reply correlation is separate from status and payload validation so callers can retry.
internal sealed class HidShortFeatureFrame
{
    private readonly int _sourceLength, _sizeOffset;
    internal int PayloadOffset { get; }
    private readonly (int, int)[] _echo;
    private readonly HashSet<byte> _variableSizeIds;
    private readonly HashSet<int> _lengths = [];

    internal HidShortFeatureFrame(PackJson layout, int sourceLength)
    {
        layout.Object("payloadOffset", "sizeOffset", "echo", "variableSizeReportIds");
        _sourceLength = sourceLength;
        PayloadOffset = layout["payloadOffset"].Integer(2, sourceLength - 4);
        _sizeOffset = layout["sizeOffset"].Integer(1, PayloadOffset - 1);
        _echo = layout["echo"].Array(1, PayloadOffset)
            .Select(x => x.Integer(0, PayloadOffset - 1)).Select(x => (x, x)).ToArray();
        if (!_echo.Contains((0, 0)) || _echo.Contains((_sizeOffset, _sizeOffset)) ||
            _echo.Distinct().Count() != _echo.Length) throw layout["echo"].Error("invalid-echo-offsets");
        _variableSizeIds = layout["variableSizeReportIds"].Array(0, 256).Select(x => x.Byte()).ToHashSet();
    }

    internal readonly record struct Variant(int Length, byte ReportId, HidReportChecksum Checksum);

    internal Variant ParseVariant(PackJson json)
    {
        json.Object("length", "reportId", "checksum");
        var length = json["length"].Integer(PayloadOffset + 3, _sourceLength - 1);
        var variant = new Variant(length, json["reportId"].Byte(), HidReportChecksum.ParseXor(json["checksum"], length - 2));
        _lengths.Add(length);
        return variant;
    }

    internal byte[] Encode(Variant variant, ReadOnlySpan<byte> source)
    {
        if (source.Length != _sourceLength)
            throw new ArgumentException($"The source feature report must be {_sourceLength} bytes.", nameof(source));

        var frame = new byte[variant.Length];
        frame[0] = variant.ReportId;
        source[1..(variant.Length - 2)].CopyTo(frame.AsSpan(1));
        frame[^2] = variant.Checksum.Calculate(frame);
        return frame;
    }

    internal bool AcceptsLength(int length, bool includeSource = false) =>
        _lengths.Contains(length) || includeSource && length == _sourceLength;

    internal bool Echoes(int offset) => _echo.Contains((offset, offset));

    internal int ParseStatusOffset(PackJson json)
    {
        var offset = json.Integer(1, PayloadOffset - 1);
        return offset == _sizeOffset || Echoes(offset) ? throw json.Error("status-overlap") : offset;
    }

    internal bool MatchesEcho(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        request.Length == response.Length && request.Length >= PayloadOffset &&
        HidReportExchange.MismatchedEcho(response, request, _echo) is null;

    internal bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        AcceptsLength(request.Length) && MatchesEcho(request, response) &&
        (_variableSizeIds.Contains(request[0]) || request[_sizeOffset] == response[_sizeOffset]);

    internal bool TryReadPayload(ReadOnlySpan<byte> report, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (!AcceptsLength(report.Length) || report[_sizeOffset] > report.Length - PayloadOffset - 2)
            return false;
        payload = report.Slice(PayloadOffset, report[_sizeOffset]);
        return true;
    }
}
