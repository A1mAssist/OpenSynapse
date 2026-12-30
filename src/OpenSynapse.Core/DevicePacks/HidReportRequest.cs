using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidReportRequest(byte[] template, (int Target, int Source)[]? copy, int? input, bool wide,
    int? invertFrom = null, (int Target, HidByteField Source)[]? fields = null, int? secondInput = null)
{
    internal int Length => template.Length;
    internal bool HasInput => input.HasValue;

    internal byte[] Encode(ReadOnlySpan<byte> previous = default, ushort value = 0, ushort second = 0)
    {
        byte[] frame = [.. template];
        if (copy is not null)
            foreach (var (target, source) in copy) frame[target] = previous[source];
        if (fields is not null)
            foreach (var (target, source) in fields) frame[target] = (byte)source.Read(previous);
        if (input is int offset)
        {
            if (wide) BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset), value);
            else frame[offset] = checked((byte)value);
        }
        if (secondInput is int y) BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(y), second);
        return Transform(frame);
    }

    // Work on our own buffer: replay callbacks may return the same response on subsequent runs.
    internal byte[] Decode(byte[] frame) => invertFrom.HasValue ? Transform([.. frame]) : frame;

    private byte[] Transform(byte[] frame)
    {
        if (invertFrom is int start)
            for (var i = start; i < frame.Length; i++) frame[i] = (byte)~frame[i];
        return frame;
    }

    internal static HidReportRequest Parse(PackJson request, int maxLength, int? previousLength, string? inputType)
    {
        request.Object("bytes", "length", "copy", "input");
        if (request.Has("copy") && !previousLength.HasValue) throw request["copy"].Error("previous-response-required");
        if (request.Has("input") && inputType is null) throw request["input"].Error("write-only");
        var bytes = request["bytes"].Array(1, maxLength).Select(value => value.Byte()).ToArray();
        if (request.Has("length")) Array.Resize(ref bytes, request["length"].Integer(bytes.Length, maxLength));
        var occupied = new HashSet<int>();
        var copy = previousLength is { } previous && request.Has("copy")
            ? Bindings(request["copy"], bytes.Length, previous, occupied) : null;
        int? input = null;
        var wide = inputType == "u16be";
        if (request.Has("input"))
        {
            var field = request["input"].Object("offset", "type");
            field["type"].Require(inputType!);
            input = field["offset"].Integer(1, bytes.Length - (wide ? 2 : 1));
            if (!occupied.Add(input.Value) || wide && !occupied.Add(input.Value + 1)) throw field["offset"].Error("overlap");
        }
        return new(bytes, copy, input, wide);
    }

    internal static (int Target, int Source)[] Bindings(PackJson json, int length, int sourceLength, HashSet<int> occupied) =>
        json.Array(1, length - 1).Select(binding =>
        {
            binding.Object("offset", "fromOffset");
            var offset = binding["offset"].Integer(1, length - 1);
            if (!occupied.Add(offset)) throw binding["offset"].Error("overlap");
            return (offset, binding["fromOffset"].Integer(0, sourceLength - 1));
        }).ToArray();
}
