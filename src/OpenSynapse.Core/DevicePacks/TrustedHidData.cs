namespace OpenSynapse.Core.DevicePacks;

internal static class TrustedHidData
{
    internal static Dictionary<ushort, T> Products<T>(PackJson rows, Func<PackJson, T> parse)
    {
        var products = new Dictionary<ushort, T>();
        foreach (var row in rows.Array(1, 256))
        {
            var product = parse(row);
            foreach (var id in row["ids"].Array(1, 256))
                if (!products.TryAdd(id.HexId(), product)) throw id.Error("duplicate-product");
        }
        return products;
    }

    internal static PackJson Load(string name) => TryLoad(name) ?? throw new PackFormatException("catalog: missing-definition");

    internal static PackJson? TryLoad(string name)
    {
        using var resource = typeof(TrustedHidData).Assembly
            .GetManifestResourceStream($"OpenSynapse.Core.DevicePacks.TrustedHid.{name}.json");
        if (resource is null) return null;
        var data = new byte[resource.Length];
        resource.ReadExactly(data);
        return PackJson.Read(name + ".json", data);
    }
}
