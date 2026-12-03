using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateHardwareProducts()
    {
        RazerLegacyMouseMappingInput[] orochi =
        [
            .. new byte[] { 1, 2, 3, 4, 5, 9, 10 }.Select(button => new RazerLegacyMouseMappingInput(
                button, 1, button switch { 9 => 8u, 10 => 9u, _ => button }, RazerHidMappingFunctions.ButtonCode, [button])),
            // CMappingP2::InitButtonInfo: physical 6 -> row 6 / scan 0x73; 7 -> row 5 / scan 0x70.
            new(0x20, 2, 0x73, RazerHidMappingFunctions.Dpi, [2]),
            new(0x21, 2, 0x70, RazerHidMappingFunctions.Dpi, [1]),
        ];
        yield return new(0x0013, "Razer Orochi (Wired)", "CMappingP2", 4000, orochi, SupportsDpiClutch: false);
        yield return new(0x0014, "Razer Orochi (Bluetooth)", "CMappingP2", 2000, orochi, SupportsDpiClutch: false);
    }
}
