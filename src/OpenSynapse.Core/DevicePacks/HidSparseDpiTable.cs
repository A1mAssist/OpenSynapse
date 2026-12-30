using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidSparseDpiTable(HidByteField count, HidByteField active, HidByteField xy,
    int disabled, int offset, int slots, int scale, int bias)
{
    internal HidByteField ActiveField => active;

    internal static HidSparseDpiTable Parse(PackJson json, int length, HashSet<int>? occupied = null,
        HidByteField? polling = null, int maxCount = 1)
    {
        json.Object("count", "active", "xy", "disabledOffset", "offset", "slots", "scale", "bias");
        HidByteField Field(string key) => HidByteField.Parse(json[key].Object("offset", "mask"), length);
        var count = Field("count");
        var active = Field("active");
        var xy = Field("xy");
        if ((xy.Mask >> xy.Shift) != 1) throw json["xy"].Error("single-bit-required");
        var disabled = json["disabledOffset"].Integer(0, length - 1);
        var slots = json["slots"].Integer(1, 8);
        var offset = json["offset"].Integer(0, length - 2 * slots);
        if (maxCount > slots || (count.Mask >> count.Shift) < maxCount || (active.Mask >> active.Shift) < maxCount)
            throw json.Error("stage-capacity");
        HidByteField[] fields = polling is { } rate ? [count, active, xy, rate] : [count, active, xy];
        if (occupied is not null && (fields.Any(f => occupied.Contains(f.Offset)) || occupied.Contains(disabled) ||
            Enumerable.Range(offset, 2 * slots).Any(occupied.Contains))) throw json.Error("overlap");
        for (var i = 1; i < fields.Length; i++)
            if (fields.Take(i).Any(f => f.Offset == fields[i].Offset && (f.Mask & fields[i].Mask) != 0))
                throw json.Error("overlap");
        if (fields.Any(f => f.Offset == disabled || f.Offset >= offset && f.Offset < offset + 2 * slots) ||
            disabled >= offset && disabled < offset + 2 * slots) throw json.Error("overlap");
        return new(count, active, xy, disabled, offset, slots,
            json["scale"].Integer(1, 255), json["bias"].Integer(0, 255));
    }

    internal PackStageTable? Read(ReadOnlySpan<byte> data, PackDpiRange range)
    {
        var size = count.Read(data);
        var selected = active.Read(data);
        var independent = xy.Read(data) != 0;
        if (size < range.MinCount || size > range.MaxCount || selected < 1 || selected > size ||
            independent && !range.IndependentAxes) return null;

        // The active ordinal counts enabled rows, not the sparse slots in the wire table.
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(size);
        for (var slot = 0; slot < slots; slot++)
        {
            if ((data[disabled] & (1 << slot)) != 0) continue;
            if (rows.Count == size) return null;
            var index = offset + (independent ? 2 * slot : slot);
            var x = (data[index] + bias) * scale;
            var y = independent ? (data[index + 1] + bias) * scale : x;
            rows.Add(new((byte)(rows.Count + 1), x, y));
        }
        if (rows.Count != size) return null;
        var table = new PackStageTable((byte)selected, rows.MoveToImmutable());
        return table.Fits(range) ? table : null;
    }
}
