using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

// The caller owns transport and permission. A report definition only encodes and validates bytes.
internal sealed class HidReportExchange(
    byte[] request, int length, IReadOnlyDictionary<int, byte> equals, byte? sum8, int? paddedLength = null,
    (int Target, int Source)[]? copy = null, (int Target, int Source)[]? echo = null, int? input = null)
{
    internal byte[] EncodeRequest() => [.. request];
    internal int Length => length;
    internal byte ResponseReportId => equals[0];

    internal bool HasInput => input.HasValue;

    internal byte[] Run(Func<byte[], byte[]> exchange, ReadOnlySpan<byte> previous = default, ushort value = 0)
    {
        var frame = EncodeRequest();
        if (copy is not null)
            foreach (var (target, source) in copy) frame[target] = previous[source];
        if (input is int offset) BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset), value);
        var response = exchange(echo is null ? frame : [.. frame]);
        Validate(response);
        if (echo is not null)
            foreach (var (target, source) in echo)
                if (response[target] != frame[source]) throw new InvalidDataException($"response.echo[{target}]");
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

    internal static HidReportExchange Parse(PackJson request, PackJson response, HashSet<int> occupied,
        bool trustedFeature = false, int? previousLength = null, bool allowInput = false)
    {
        request.Object("bytes", "length", "copy", "input");
        if (request.Has("copy") && !previousLength.HasValue) throw request["copy"].Error("previous-response-required");
        if (request.Has("input") && !allowInput) throw request["input"].Error("write-only");
        var maxLength = trustedFeature ? 1024 : 65;
        var bytes = request["bytes"].Array(1, maxLength).Select(value => value.Byte()).ToArray();
        if (request.Has("length")) Array.Resize(ref bytes, request["length"].Integer(bytes.Length, maxLength));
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
        if (response.Has("checksum"))
        {
            var checksum = response["checksum"].Object("type", "value");
            checksum["type"].Require("sum8");
            sum8 = checksum["value"].Byte();
        }
        int? padded = trustedFeature && response.Has("paddedLength")
            ? response["paddedLength"].Integer(length + 1, 1024) : null;
        var requestOffsets = new HashSet<int>();
        var copy = previousLength is { } previous && request.Has("copy")
            ? Bindings(request["copy"], bytes.Length, previous, requestOffsets) : null;
        int? input = null;
        if (request.Has("input"))
        {
            var field = request["input"].Object("offset", "type");
            field["type"].Require("u16be");
            input = field["offset"].Integer(1, bytes.Length - 2);
            if (!requestOffsets.Add(input.Value) || !requestOffsets.Add(input.Value + 1)) throw field["offset"].Error("overlap");
        }
        var echo = response.Has("echo") ? Bindings(response["echo"], length, bytes.Length, occupied) : null;
        return new(bytes, length, equals, sum8, padded, copy, echo, input);
    }

    private static (int Target, int Source)[] Bindings(PackJson json, int length, int sourceLength, HashSet<int> occupied) =>
        json.Array(1, length - 1).Select(binding =>
        {
            binding.Object("offset", "fromOffset");
            var offset = binding["offset"].Integer(1, length - 1);
            if (!occupied.Add(offset)) throw binding["offset"].Error("overlap");
            return (offset, binding["fromOffset"].Integer(0, sourceLength - 1));
        }).ToArray();
}
