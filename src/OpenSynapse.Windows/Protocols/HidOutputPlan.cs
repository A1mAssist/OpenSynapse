using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum HidOutputMethod { Stream, Control, Feature }

// Trusted host channels only. A report may select a wire operation, never access flags or handle policy.
internal sealed class HidOutputPlan
{
    private readonly (int Target, int Source)[] _echo = [];
    private readonly int _requestLength, _minimumReply;
    private readonly byte? _replyId;
    internal HidOutputMethod Method { get; }
    internal TimeSpan? Timeout { get; }
    internal int Sends { get; }
    internal int Reads { get; }
    internal TimeSpan Delay { get; }
    internal int InputLength { get; }

    internal HidOutputPlan(PackJson data, int requestLength = 0, bool allowResend = false)
    {
        data.Object("method", "timeoutMs", "sends", "input");
        Method = data["method"].Text() switch
        {
            "stream" => HidOutputMethod.Stream,
            "control" => HidOutputMethod.Control,
            "feature" => HidOutputMethod.Feature,
            _ => throw data["method"].Error("unknown-method"),
        };
        if (data.Has("timeoutMs")) Timeout = TimeSpan.FromMilliseconds(data["timeoutMs"].Integer(1, 5000));
        Sends = data.Has("sends") ? data["sends"].Integer(1, allowResend ? 5 : 1) : 1;
        _requestLength = requestLength;
        if (!data.Has("input"))
        {
            if (!Timeout.HasValue || Sends != 1) throw data.Error("write-requires-single-send-and-timeout");
            return;
        }
        if (requestLength < 1 || Method == HidOutputMethod.Feature) throw data.Error("invalid-query-channel");
        var input = data["input"].Object("length", "reads", "delayMs", "reportId", "echo");
        InputLength = input["length"].Integer(1, 1024);
        Reads = input.Has("reads") ? input["reads"].Integer(1, 10) : 1;
        if (input.Has("delayMs")) Delay = TimeSpan.FromMilliseconds(input["delayMs"].Integer(1, 100));
        if (input.Has("reportId")) _replyId = input["reportId"].Byte();
        if (input.Has("echo")) _echo = HidReportRequest.Bindings(input["echo"], InputLength, requestLength, []);
        _minimumReply = _echo.Length == 0 ? 1 : _echo.Max(binding => binding.Target) + 1;
        if (Sends > 1 && (_echo.Length == 0 || !_replyId.HasValue)) throw input.Error("resend-requires-correlation");
    }

    internal void Validate(int length, bool query)
    {
        if (length < 1 || length < _requestLength || Method == HidOutputMethod.Control && length != _requestLength)
            throw new ArgumentException("Invalid HID output report length.");
        if (query && InputLength == 0) throw new InvalidOperationException("This channel is write-only.");
    }

    internal bool Echoes(int offset) => _echo.Contains((offset, offset));
    internal byte InputId(byte requestId) => _replyId ?? requestId;

    internal bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (response.Length < _minimumReply || HidReportExchange.MismatchedEcho(response, request, _echo) is not null)
            return false;
        if (Method == HidOutputMethod.Control && response[0] != InputId(request[0]))
            throw new InvalidDataException("Unexpected HID input report ID.");
        return !_replyId.HasValue || response[0] == _replyId.Value;
    }
}
