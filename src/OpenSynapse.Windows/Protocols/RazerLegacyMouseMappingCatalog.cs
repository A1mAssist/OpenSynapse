namespace OpenSynapse.Windows.Protocols;

public sealed record RazerLegacyMouseMappingInput(byte ButtonId, uint InputType, uint InputCode,
    byte DefaultFunctionId, IReadOnlyList<byte> DefaultData);

public sealed record RazerLegacyMouseMappingProduct(ushort ProductId, string Name, string MappingBranch,
    int MaximumDpi, IReadOnlyList<RazerLegacyMouseMappingInput> Inputs, bool SupportsDpiClutch = true);

public static partial class RazerLegacyMouseMappingCatalog
{
    public static IReadOnlyList<RazerLegacyMouseMappingProduct> Products { get; } =
        CreateOuroborosProducts().Concat(CreateNagaProducts()).Concat(CreateStandardProducts())
            .Concat(CreateHardwareProducts()).Concat(CreateDeathAdderProducts()).ToArray();

    public static RazerLegacyMouseMappingProduct? Find(ushort productId) =>
        Products.FirstOrDefault(product => product.ProductId == productId);

    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateOuroborosProducts()
    {
        // Ouroboros 1.12 ships one profile/source layout for the wired mouse and its wireless dock.
        var inputs = RazerLegacyMouseWire.Inputs("five", "taipan", "clutch");
        yield return new(0x0032, "Razer Ouroboros", "CMapping", 8200, inputs);
        yield return new(0x0033, "Razer Ouroboros Gaming Dock", "CMapping", 8200, inputs, SupportsDpiClutch: false);
    }
}
