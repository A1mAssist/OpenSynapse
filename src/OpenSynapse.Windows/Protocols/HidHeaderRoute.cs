using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum HidDeadline { Call, Reply, Exchange }
internal enum HidInterruption { IoError, Reopen }

// All persistent Feature routes use the same handle, gate, cancellation and polling engine.
internal abstract class HidSessionRoute
{
    internal abstract int ReadLength { get; }
    internal abstract byte ReportId { get; }
    internal abstract HidFeaturePolling Polling { get; }
    internal abstract HidDeadline Deadline { get; }
    internal virtual HidInterruption Interruption => HidInterruption.IoError;
    internal virtual bool RequiredReply => false;
    internal virtual bool UseStream(ReadOnlySpan<byte> report) => false;
    internal virtual bool FallbackOnInvalidParameter => false;
    internal virtual bool CanSkipReply(byte[] request) => true;
    internal abstract byte[] Prepare(byte[] report, ref byte counter);
    internal abstract byte[]? Extract(byte[] request, byte[] reply, byte[] selectors);
}

// Output-first routes may require Feature for a subset of commands on one report layout.
// Names reference the same command templates used by the encoder, not a second opcode table.
internal sealed class HidStreamWrites
{
    private readonly HashSet<ushort> _products;
    private readonly HashSet<(byte, byte)> _feature;
    private readonly int _readLength, _class, _id;
    internal bool FallbackOnInvalidParameter { get; }

    internal HidStreamWrites(PackJson data, int classOffset, int idOffset, Func<string, byte[]> request)
    {
        data.Object("fallbackOnInvalidParameter", "featureProducts", "featureReadLength", "featureCommands");
        FallbackOnInvalidParameter = data["fallbackOnInvalidParameter"].Boolean();
        _products = data["featureProducts"].Array(1, 256).Select(value => value.HexId()).ToHashSet();
        _readLength = data["featureReadLength"].Integer(1, 1024);
        _class = classOffset;
        _id = idOffset;
        _feature = data["featureCommands"].Array(1, 64).Select(name =>
        {
            var command = request(name.Text());
            return (command[_class], command[_id]);
        }).ToHashSet();
    }

    internal bool UseStream(ushort product, int readLength, ReadOnlySpan<byte> request) =>
        readLength != _readLength || !_products.Contains(product) || !_feature.Contains((request[_class], request[_id]));
}

internal sealed class HidHeaderMatcher(byte reportId, int statusOffset, byte[] accepted, int headerOffset)
{
    internal byte ReportId => reportId;

    internal bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> selectors) =>
        response.Length >= headerOffset + selectors.Length && response[0] == reportId &&
        accepted.AsSpan().Contains(response[statusOffset]) && response.Slice(headerOffset, selectors.Length).SequenceEqual(selectors);
}

internal sealed class HidHeaderRoute : HidSessionRoute
{
    private readonly HidHeaderMatcher _matcher;
    private readonly int _writeLength;
    private readonly HidStreamWrites? _stream;
    private readonly ushort _product;
    internal override int ReadLength { get; }
    internal override byte ReportId => _matcher.ReportId;
    internal override HidFeaturePolling Polling { get; }
    internal override HidDeadline Deadline { get; }
    internal override HidInterruption Interruption { get; }
    internal override bool FallbackOnInvalidParameter => _stream?.FallbackOnInvalidParameter == true;

    internal HidHeaderRoute(PackJson session, int writeLength, int readLength, HidHeaderMatcher matcher,
        HidStreamWrites? stream = null, ushort product = 0)
    {
        session.Object("polling", "deadline", "interruption");
        _writeLength = writeLength;
        ReadLength = readLength > 0 ? readLength : throw new ArgumentOutOfRangeException(nameof(readLength));
        _matcher = matcher;
        _stream = stream;
        _product = product;
        Deadline = session["deadline"].Text() switch
        {
            "exchange" => HidDeadline.Exchange, "reply" => HidDeadline.Reply,
            _ => throw session["deadline"].Error("unsupported-value"),
        };
        Interruption = session["interruption"].Text() switch
        {
            "reopen" => HidInterruption.Reopen, "io-error" => HidInterruption.IoError,
            _ => throw session["interruption"].Error("unsupported-value"),
        };
        Polling = HidFeaturePolling.Load(session["polling"].Text(), allowResend: Deadline == HidDeadline.Exchange);
    }

    internal override bool UseStream(ReadOnlySpan<byte> report) => _stream?.UseStream(_product, ReadLength, report) == true;

    internal override byte[] Prepare(byte[] report, ref byte counter)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Length != _writeLength || report[0] != ReportId)
            throw new ArgumentException("Unexpected HID request length or report ID.", nameof(report));
        return report.ToArray();
    }

    internal override byte[]? Extract(byte[] request, byte[] reply, byte[] selectors) =>
        _matcher.Matches(reply, selectors) ? reply : null;
}
