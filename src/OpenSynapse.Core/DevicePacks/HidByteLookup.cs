namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidByteLookup(HidByteField field, IReadOnlyDictionary<int, int> values)
{
    internal (byte Code, int Value)[] Entries => values.Select(pair => ((byte)(pair.Key << @field.Shift), pair.Value)).ToArray();
    internal int Code(ReadOnlySpan<byte> report) => field.Read(report);
    internal int? Read(ReadOnlySpan<byte> report) => values.TryGetValue(Code(report), out var value) ? value : null;

    internal byte Encode(int value)
    {
        foreach (var (code, entry) in values)
            if (entry == value) return (byte)(code << field.Shift);
        throw new ArgumentOutOfRangeException(nameof(value));
    }

    internal static HidByteLookup Parse(PackJson json, int length, int min, int max, HashSet<int>? occupied = null)
    {
        json.Object("offset", "mask", "values");
        var field = HidByteField.Parse(json, length);
        if (occupied?.Add(field.Offset) == false) throw json["offset"].Error("overlap");
        var limit = field.Mask >> field.Shift;
        var map = new Dictionary<int, int>();
        foreach (var item in json["values"].Array(1, 16))
        {
            item.Object("code", "value");
            if (!map.TryAdd(item["code"].Integer(0, limit), item["value"].Integer(min, max)))
                throw item["code"].Error("duplicate");
        }
        return new(field, map);
    }
}
