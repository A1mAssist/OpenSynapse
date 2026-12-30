using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum HidDeadline { Call, Reply, Exchange }
internal enum HidInterruption { IoError, Reopen, Timeout }

// All persistent Feature routes use the same handle, gate, cancellation and polling engine.
internal abstract class HidSessionRoute
{
    internal abstract int ReadLength { get; }
    internal abstract byte ReportId { get; }
    internal abstract HidFeaturePolling Polling { get; }
    internal abstract HidDeadline Deadline { get; }
    internal virtual HidInterruption Interruption => HidInterruption.IoError;
    internal virtual bool RequiredReply => false;
    internal virtual HidAuxiliaryReports? Auxiliary => null;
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
    private readonly (int Target, int Source)[] _echo = [];
    private readonly (byte[] Command, (int Target, int Source)[] Echo)[] _extra = [];
    internal byte ReportId => reportId;

    // Echoes can differ by command. Resolve named templates once, never via a caller-provided predicate.
    internal HidHeaderMatcher(PackJson data, int length, byte reportId, Func<string, byte[]> template)
        : this(reportId, data["status"].Integer(1, length - 1), [data["success"].Byte()], length)
    {
        data.Object("status", "success", "echo", "extraEcho");
        HashSet<int> occupied = [data["status"].Byte()];
        _echo = HidReportRequest.Bindings(data["echo"], length, length, occupied);
        if (!data.Has("extraEcho")) return;
        _extra = data["extraEcho"].Array(1, 64).Select(row =>
        {
            row.Object("command", "echo");
            var command = template(row["command"].Identifier());
            if (command.Length < length) throw row.Error("short-template");
            return (command, HidReportRequest.Bindings(row["echo"], length, length, [.. occupied]));
        }).ToArray();
    }

    internal bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> selectors, ReadOnlySpan<byte> request = default)
    {
        if (response.Length < headerOffset + selectors.Length || response[0] != reportId ||
            !accepted.AsSpan().Contains(response[statusOffset])) return false;
        if (_echo.Length == 0) return response.Slice(headerOffset, selectors.Length).SequenceEqual(selectors);
        if (!selectors.IsEmpty || request.Length < headerOffset || HidReportExchange.MismatchedEcho(response, request, _echo) is not null)
            return false;
        foreach (var (command, echo) in _extra)
        {
            if (HidReportExchange.MismatchedEcho(response, command, _echo) is null &&
                HidReportExchange.MismatchedEcho(response, request, echo) is not null) return false;
        }
        return true;
    }
}

// Optional output handshake and control input live on the same handle as Feature requests.
internal sealed class HidAuxiliaryReports
{
    internal byte[] Handshake { get; }
    internal int OutputLength { get; }
    internal byte InputId { get; }
    internal int InputLength { get; }
    internal HidFeaturePolling Polling { get; }

    internal HidAuxiliaryReports(PackJson data, byte[] handshake)
    {
        data.Object("outputLength", "inputLength", "inputId", "polling");
        OutputLength = data["outputLength"].Integer(1, 1024);
        if (handshake.Length != OutputLength) throw data.Error("unexpected-handshake-length");
        Handshake = handshake;
        InputLength = data["inputLength"].Integer(1, 1024);
        InputId = data["inputId"].Byte();
        Polling = HidFeaturePolling.Load(data["polling"].Text());
    }

    internal byte[]? Extract(byte[] report) => report.Length == InputLength && report[0] == InputId ? report : null;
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
    internal override HidAuxiliaryReports? Auxiliary { get; }
    internal override bool FallbackOnInvalidParameter => _stream?.FallbackOnInvalidParameter == true;

    internal HidHeaderRoute(PackJson session, int writeLength, int readLength, HidHeaderMatcher matcher,
        HidStreamWrites? stream = null, ushort product = 0, HidAuxiliaryReports? auxiliary = null)
    {
        session.Object("polling", "deadline", "interruption");
        _writeLength = writeLength;
        ReadLength = readLength > 0 ? readLength : throw new ArgumentOutOfRangeException(nameof(readLength));
        _matcher = matcher;
        _stream = stream;
        _product = product;
        Auxiliary = auxiliary;
        Deadline = session["deadline"].Text() switch
        {
            "exchange" => HidDeadline.Exchange, "reply" => HidDeadline.Reply,
            _ => throw session["deadline"].Error("unsupported-value"),
        };
        Interruption = session["interruption"].Text() switch
        {
            "reopen" => HidInterruption.Reopen, "io-error" => HidInterruption.IoError, "timeout" => HidInterruption.Timeout,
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
        _matcher.Matches(reply, selectors, request) ? reply : null;
}
