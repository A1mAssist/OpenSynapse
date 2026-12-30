namespace OpenSynapse.Core.DevicePacks;

// The caller owns transport and permission. A report definition only encodes and validates bytes.
internal sealed class HidReportExchange(
    byte[] request, int length, IReadOnlyDictionary<int, byte> equals, byte? sum8, int? paddedLength = null)
{
    internal byte[] EncodeRequest() => [.. request];
    internal byte ResponseReportId => equals[0];

    internal byte[] Run(Func<byte[], byte[]> exchange)
    {
        var response = exchange(EncodeRequest());
        Validate(response);
        return response;
    }

    internal void Validate(ReadOnlySpan<byte> response)
    {
        if (response.Length != length && response.Length != paddedLength) throw new InvalidDataException("response.length");
        foreach (var (offset, value) in equals)
            if (response[offset] != value) throw new InvalidDataException($"response.equals[{offset}]");
        if (sum8 is { } expected)
        {
            var sum = 0;
            foreach (var value in response) sum += value;
            if ((byte)(sum & 255) != expected) throw new InvalidDataException("response.checksum");
        }
    }

    internal static HidReportExchange Parse(PackJson request, PackJson response, HashSet<int> occupied, bool trustedFeature = false)
    {
        var bytes = request.Object("bytes")["bytes"].Array(1, 64).Select(value => value.Byte()).ToArray();
        var length = response["length"].Integer(1, trustedFeature ? 1024 : 64);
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
        if (response.Has("checksum"))
        {
            var checksum = response["checksum"].Object("type", "value");
            checksum["type"].Require("sum8");
            sum8 = checksum["value"].Byte();
        }
        int? padded = trustedFeature && response.Has("paddedLength")
            ? response["paddedLength"].Integer(length + 1, 1024) : null;
        return new(bytes, length, equals, sum8, padded);
    }
}
