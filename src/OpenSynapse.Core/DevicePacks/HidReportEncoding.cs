namespace OpenSynapse.Core.DevicePacks;

// Encoded frames are returned to the offline fixture, not sent to the exchange callback.
internal sealed class HidReportEncoding(HidReportSequence? prepare, HidReportRequest[] frames, IReadOnlyDictionary<int, byte>? codes,
    Func<byte, byte[]>? rateFrame = null)
{
    internal static HidReportEncoding Parse(PackJson operation, IReadOnlyList<int>? rates)
    {
        operation.Object("prepare", "frames", "values");
        if (operation.Has("values") != (rates is not null)) throw operation.Error("capability-mismatch");
        HidReportSequence? prepare = null;
        int? previousLength = null;
        if (operation.Has("prepare"))
        {
            prepare = HidReportSequence.Parse(operation["prepare"], false, out var length, out _);
            previousLength = length;
        }
        var frames = operation["frames"].Array(1, 4).Select(frame => HidReportRequest.Parse(frame, 65, previousLength, "u8")).ToArray();
        if (!frames.Any(frame => frame.HasInput)) throw operation["frames"].Error("input-required");
        Dictionary<int, byte>? codes = null;
        if (rates is not null)
        {
            codes = new();
            var taken = new HashSet<byte>();
            foreach (var entry in operation["values"].Array(rates.Count, rates.Count))
            {
                entry.Object("value", "code");
                var rate = entry["value"].Integer(1, 8000);
                var code = entry["code"].Byte();
                if (!rates.Contains(rate) || !taken.Add(code) || !codes.TryAdd(rate, code)) throw entry.Error("unsupported-or-duplicate");
            }
        }
        return new(prepare, frames, codes);
    }

    internal byte[][] Encode(Func<byte[], byte[]> exchange, ushort input, ushort second = 0)
    {
        var reply = prepare?.Run(exchange).Reply ?? [];
        return frames.Select(frame => frame.Encode(reply, input, second)).ToArray();
    }

    internal byte[][] EncodeRate(Func<byte[], byte[]> exchange, int hz)
    {
        if (!codes!.TryGetValue(hz, out var code)) throw new ArgumentOutOfRangeException(nameof(hz));
        return rateFrame is null ? Encode(exchange, code) : [rateFrame(code)];
    }
}
