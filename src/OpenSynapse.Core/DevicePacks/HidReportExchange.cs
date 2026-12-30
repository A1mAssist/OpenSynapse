namespace OpenSynapse.Core.DevicePacks;

// The caller owns transport and permission. A report definition only encodes and validates bytes.
internal sealed class HidReportExchange(
    HidReportRequest request, int length, IReadOnlyDictionary<int, byte> equals, byte? sum8, int? paddedLength,
    (int Target, int Source)[]? echo, bool tailSum = false, string? headerError = null,
    Action<byte[], byte[]>? validateHeader = null, Func<string, string>? validationError = null)
{
    internal byte[] EncodeRequest() => request.Encode();
    internal int Length => length;
    internal byte ResponseReportId => equals[0];

    internal bool HasInput => request.HasInput;

    internal HidReportRequest Request => request;
    internal bool EchoesRequest => echo is not null || validateHeader is not null;

    internal byte[] Check(byte[] response, byte[] frame)
    {
        try
        {
            validateHeader?.Invoke(frame, response);
            if (response.Length == length || response.Length == paddedLength) response = request.Decode(response);
            Validate(response);
            if (echo is not null && MismatchedEcho(response, request.Decode(frame), echo) is int target)
                throw new InvalidDataException($"response.echo[{target}]");
            return response;
        }
        catch (InvalidDataException error) when (headerError is not null)
        {
            throw new InvalidDataException(headerError, error);
        }
    }

    internal void Validate(ReadOnlySpan<byte> response)
    {
        InvalidDataException Invalid(string reason) => new(validationError?.Invoke(reason) ?? reason);
        if (response.Length != length && response.Length != paddedLength) throw Invalid("response.length");
        foreach (var (offset, value) in equals)
            if (response[offset] != value) throw Invalid($"response.equals[{offset}]");
        if (tailSum ? new HidReportChecksum(false, 0).Calculate(response[..^1]) != response[^1] :
            sum8 is { } expected && new HidReportChecksum(false, 0).Calculate(response) != expected)
            throw Invalid("response.checksum");
    }

    internal static int? MismatchedEcho(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request,
        ReadOnlySpan<(int Target, int Source)> echo)
    {
        foreach (var (target, source) in echo)
            if (response[target] != request[source]) return target;
        return null;
    }

    internal static HidReportExchange Parse(PackJson request, PackJson response, HashSet<int> occupied,
        bool trustedFeature = false, int? previousLength = null, bool allowInput = false, Func<string, string>? validationError = null)
    {
        var maxLength = trustedFeature ? 1024 : 65;
        var template = HidReportRequest.Parse(request, maxLength, previousLength, allowInput ? "u16be" : null);
        var length = response["length"].Integer(1, maxLength);
        var equals = new Dictionary<int, byte>();
        foreach (var check in response["equals"].Array(1, length))
        {
            check.Object("offset", "value");
            var offset = check["offset"].Integer(0, length - 1);
            if (!occupied.Add(offset)) throw check["offset"].Error("overlap");
            equals.Add(offset, check["value"].Byte());
        }
        if (!equals.ContainsKey(0)) throw response["equals"].Error("report-id-required");
        byte? sum8 = null;
        var tailSum = false;
        if (response.Has("checksum"))
        {
            var checksum = response["checksum"].Object("type", "value");
            if (checksum["type"].Text() == "sum8-tail")
            {
                checksum.Object("type");
                if (!occupied.Add(length - 1)) throw checksum.Error("overlap");
                tailSum = true;
            }
            else
            {
                checksum["type"].Require("sum8");
                sum8 = checksum["value"].Byte();
            }
        }
        int? padded = trustedFeature && response.Has("paddedLength")
            ? response["paddedLength"].Integer(length + 1, 1024) : null;
        var echo = response.Has("echo") ? HidReportRequest.Bindings(response["echo"], length, template.Length, occupied) : null;
        return new(template, length, equals, sum8, padded, echo, tailSum, validationError: validationError);
    }
}
