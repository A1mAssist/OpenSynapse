using OpenSynapse.Windows.Devices;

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
        RazerLegacyMouseMappingInput[] inputs =
        [
            .. new byte[] { 1, 2, 3, 4, 5, 9, 10 }.Select(button => new RazerLegacyMouseMappingInput(
                button, 1, button switch { 9 => 8u, 10 => 9u, _ => button },
                RazerHidMappingFunctions.ButtonCode, [button])),
            new(0x20, 5, 0x20, RazerHidMappingFunctions.Dpi, [1]),
            new(0x21, 5, 0x21, RazerHidMappingFunctions.Dpi, [2]),
            new(0x22, 5, 0x22, RazerHidMappingFunctions.ButtonCode, [4]),
            new(0x23, 5, 0x23, RazerHidMappingFunctions.ButtonCode, [5]),
            new(0x24, 5, 0x24, RazerHidMappingFunctions.Dpi, [5, 3, 32, 3, 32]),
            new(0x25, 5, 0x25, RazerHidMappingFunctions.Dpi, [5, 3, 32, 3, 32]),
        ];
        yield return new(0x0032, "Razer Ouroboros", "CMapping", 8200, inputs);
        yield return new(0x0033, "Razer Ouroboros Gaming Dock", "CMapping", 8200, inputs, SupportsDpiClutch: false);
    }
}
