using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum HidOutputMethod { Stream, Control, Feature }

// Some reply fields advance a request byte instead of echoing it verbatim. Never wrap on overflow.
internal readonly record struct HidDeltaEcho(int Target, int Source, int Delta)
{
    internal bool Matches(ReadOnlySpan<byte> reply, byte value) => reply[Target] == value + Delta;
}

// Trusted host channels only. A report may select a wire operation, never access flags or handle policy.
internal sealed record HidOutputPlan
{
    private readonly (int Target, int Source)[] _echo = [];
    private readonly HidDeltaEcho[] _deltaEcho = [];
    private readonly int _requestLength, _minimumReply;
    private readonly byte? _replyId;
    private int OutputLength { get; init; }
    internal ReadOnlySpan<HidDeltaEcho> DeltaEcho => _deltaEcho;
    internal HidOutputMethod Method { get; }
    internal TimeSpan? Timeout { get; }
    internal TimeSpan GateTimeout { get; } = System.Threading.Timeout.InfiniteTimeSpan;
    internal int Sends { get; }
    internal int Reads { get; }
    internal TimeSpan Delay { get; }
    internal int InputLength { get; }
    internal int BufferLength { get; private init; }
    internal byte? OptionalPrefix { get; }
    internal bool UntilMatch { get; }

    internal HidOutputPlan(PackJson data, int requestLength = 0, bool allowResend = false)
    {
        data.Object("method", "timeoutMs", "gateTimeoutMs", "sends", "input");
        Method = data["method"].Text() switch
        {
            "stream" => HidOutputMethod.Stream,
            "control" => HidOutputMethod.Control,
            "feature" => HidOutputMethod.Feature,
            _ => throw data["method"].Error("unknown-method"),
        };
        if (data.Has("timeoutMs")) Timeout = TimeSpan.FromMilliseconds(data["timeoutMs"].Integer(1, 5000));
        if (data.Has("gateTimeoutMs")) GateTimeout = TimeSpan.FromMilliseconds(data["gateTimeoutMs"].Integer(1, 5000));
        Sends = data.Has("sends") ? data["sends"].Integer(1, allowResend ? 5 : 1) : 1;
        _requestLength = requestLength;
        if (!data.Has("input"))
        {
            if (!Timeout.HasValue || Sends != 1) throw data.Error("write-requires-single-send-and-timeout");
            return;
        }
        if (requestLength < 1 || Method == HidOutputMethod.Feature) throw data.Error("invalid-query-channel");
        var input = data["input"].Object("length", "reads", "delayMs", "reportId", "echo", "optionalPrefix", "untilMatch", "deltaEcho");
        BufferLength = InputLength = input["length"].Integer(1, 1024);
        Reads = input.Has("reads") ? input["reads"].Integer(1, 10) : 1;
        if (input.Has("delayMs")) Delay = TimeSpan.FromMilliseconds(input["delayMs"].Integer(1, 100));
        if (input.Has("reportId")) _replyId = input["reportId"].Byte();
        if (input.Has("optionalPrefix"))
        {
            if (Method != HidOutputMethod.Stream || _replyId.HasValue) throw input.Error("prefix-requires-payload-stream");
            OptionalPrefix = input["optionalPrefix"].Byte();
        }
        // After removing the optional report prefix, byte zero is payload.
        HashSet<int> occupied = OptionalPrefix.HasValue ? [] : [0];
        if (input.Has("echo")) _echo = HidReportRequest.Bindings(input["echo"], InputLength, requestLength, occupied);
        if (input.Has("deltaEcho"))
            _deltaEcho = input["deltaEcho"].Array(1, InputLength).Select(field =>
            {
                field.Object("offset", "fromOffset", "delta");
                var target = field["offset"].Integer(0, InputLength - 1);
                if (!occupied.Add(target)) throw field.Error("overlap");
                return new HidDeltaEcho(target, field["fromOffset"].Integer(0, requestLength - 1), field["delta"].Byte());
            }).ToArray();
        _minimumReply = occupied.Count == 0 ? 1 : occupied.Max() + 1;
        UntilMatch = input.Has("untilMatch") && input["untilMatch"].Boolean();
        if (UntilMatch && (Method != HidOutputMethod.Stream || !Timeout.HasValue || Sends != 1 ||
            input.Has("reads") || _echo.Length + _deltaEcho.Length == 0)) throw input.Error("invalid-stream-poll");
        if (Sends > 1 && (_echo.Length == 0 || !_replyId.HasValue)) throw input.Error("resend-requires-correlation");
    }

    internal bool Supports(int input, int output) => Method == HidOutputMethod.Stream && InputLength > 0 &&
        (input == InputLength || OptionalPrefix.HasValue && input == InputLength + 1) && output >= _requestLength;

    // Keep the descriptor's read buffer size separate from the normalized payload size.
    internal HidOutputPlan Bind(int input, int output) => Supports(input, output)
        ? this with { BufferLength = input, OutputLength = output }
        : throw new ArgumentException("HID descriptor does not match the report plan.");

    internal byte[] Frame(ReadOnlyMemory<byte> request)
    {
        if (OutputLength <= request.Length) return request.ToArray();
        var frame = new byte[OutputLength];
        request.CopyTo(frame);
        return frame;
    }

    internal byte[] NormalizeInput(byte[] buffer, int read)
    {
        if (OptionalPrefix is byte prefix && read != InputLength)
        {
            if (read == InputLength + 1 && buffer[0] == prefix) return buffer[1..read];
            throw new InvalidDataException("Unexpected HID input payload length or report prefix.");
        }
        return read == buffer.Length ? buffer : buffer[..read];
    }

    internal void Validate(int length, bool query)
    {
        if (length < 1 || length < _requestLength || (Method == HidOutputMethod.Control || OutputLength != 0) && length != _requestLength)
            throw new ArgumentException("Invalid HID output report length.");
        if (query && InputLength == 0) throw new InvalidOperationException("This channel is write-only.");
    }

    internal bool Echoes(int offset) => _echo.Contains((offset, offset));
    internal byte InputId(byte requestId) => _replyId ?? requestId;

    internal bool Matches(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (response.Length < _minimumReply || HidReportExchange.MismatchedEcho(response, request, _echo) is not null)
            return false;
        foreach (var field in _deltaEcho)
            if (!field.Matches(response, request[field.Source])) return false;
        if (Method == HidOutputMethod.Control && response[0] != InputId(request[0]))
            throw new InvalidDataException("Unexpected HID input report ID.");
        return !_replyId.HasValue || response[0] == _replyId.Value;
    }
}
