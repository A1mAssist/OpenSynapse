using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum FeatureReplyDisposition { Success, ReadAgain, SendAgain, Unsupported, Failed }

// A single unframed reply has no polling, matching or status semantics. Framed exchanges
// opt into a bounded polling profile, echo policy and explicit status classes in trusted data.
internal sealed class HidFeaturePlan
{
    internal sealed record Messages(string Invalid, string Open, string Write, string Read, string Occupied,
        string? NoMatch = null, string? Unsupported = null, string? Command = null);

    private readonly HidShortFeatureFrame? _frame;
    private readonly int _length, _statusOffset, _traceLength;
    private readonly byte _reportId;
    private readonly bool _checkSize, _includeSource, _writeOnly;
    private readonly Dictionary<byte, FeatureReplyDisposition> _statuses = [];
    internal HidFeaturePolling Polling { get; }
    internal Messages Errors { get; }
    internal bool RetryReadErrors { get; }

    internal HidFeaturePlan(int length, byte reportId, TimeSpan timeout, Messages errors)
    {
        _length = length;
        _reportId = reportId;
        Polling = new(1, 1, TimeSpan.Zero, timeout);
        Errors = errors;
    }

    internal HidFeaturePlan(PackJson policy, HidShortFeatureFrame frame, PackJson status, Messages errors)
    {
        policy.Object("polling", "includeSource", "checkSize", "resendOnStatus", "retryReadErrors", "allowWriteOnly", "traceHeader");
        _frame = frame;
        Errors = errors;
        Polling = HidFeaturePolling.Load(policy["polling"].Text(), allowResend: true);
        _includeSource = policy["includeSource"].Boolean();
        _checkSize = policy["checkSize"].Boolean();
        _writeOnly = policy["allowWriteOnly"].Boolean();
        RetryReadErrors = policy["retryReadErrors"].Boolean();
        _traceLength = policy["traceHeader"].Boolean() ? frame.PayloadOffset : 0;
        var resend = policy["resendOnStatus"].Boolean();
        if ((_includeSource && _checkSize) || (resend && Polling.Sends == 1))
            throw policy.Error("invalid-feature-policy");

        status.Object("offset", "success", "readAgain", "sendAgain", "unsupported");
        _statusOffset = frame.ParseStatusOffset(status["offset"]);
        Add(status["success"], FeatureReplyDisposition.Success);
        Add(status["unsupported"], FeatureReplyDisposition.Unsupported);
        foreach (var code in status["readAgain"].Array(1, 256)) Add(code, FeatureReplyDisposition.ReadAgain);
        foreach (var code in status["sendAgain"].Array(1, 256))
            Add(code, resend ? FeatureReplyDisposition.SendAgain : FeatureReplyDisposition.Failed);
        void Add(PackJson code, FeatureReplyDisposition disposition)
        {
            if (!_statuses.TryAdd(code.Byte(), disposition)) throw code.Error("duplicate-feature-status");
        }
    }

    internal void Validate(ReadOnlySpan<byte> request, bool query = true)
    {
        if (!query && !_writeOnly) throw new InvalidOperationException("This feature exchange requires a reply.");
        if (_frame is null)
        {
            if (request.IsEmpty || request.Length != _length || request[0] != _reportId) throw new InvalidDataException(Errors.Invalid);
        }
        else if (!_frame.AcceptsLength(request.Length, _includeSource)) throw new ArgumentException(Errors.Invalid, nameof(request));
    }

    internal bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        _frame is null || (_checkSize ? _frame.Matches(request, response) :
            _frame.AcceptsLength(request.Length, _includeSource) && _frame.MatchesEcho(request, response));

    internal FeatureReplyDisposition Disposition(ReadOnlySpan<byte> response) => _frame is null
        ? FeatureReplyDisposition.Success
        : _statuses.GetValueOrDefault(response[_statusOffset], FeatureReplyDisposition.Failed);

    internal HidReply Evaluate(byte[] request, byte[] response)
    {
        if (!Matches(request, response)) return HidReply.ReadAgain;
        return Disposition(response) switch
        {
            FeatureReplyDisposition.Success => new(response),
            FeatureReplyDisposition.ReadAgain => HidReply.ReadAgain,
            FeatureReplyDisposition.SendAgain => HidReply.SendAgain,
            FeatureReplyDisposition.Unsupported => throw new NotSupportedException(Errors.Unsupported),
            _ => throw new InvalidOperationException($"{Errors.Command} failed with status 0x{response[_statusOffset]:X2}."),
        };
    }

    internal TimeoutException Timeout(byte[] request, byte[]? last, string? failure)
    {
        var reason = failure ?? Errors.NoMatch;
        if (_traceLength == 0) return new(reason);
        string Header(byte[]? bytes) => bytes is null ? "none" : Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, _traceLength)));
        return new($"{reason} Request header={Header(request)}; last response header={Header(last)}.");
    }
}
