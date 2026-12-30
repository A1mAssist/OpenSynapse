namespace OpenSynapse.Core.DevicePacks;

internal static class TrustedHidData
{
    internal static PackJson Load(string name)
    {
        using var resource = typeof(TrustedHidData).Assembly
            .GetManifestResourceStream($"OpenSynapse.Core.DevicePacks.TrustedHid.{name}.json")!;
        var data = new byte[resource.Length];
        resource.ReadExactly(data);
        return PackJson.Read(name + ".json", data);
    }
}
