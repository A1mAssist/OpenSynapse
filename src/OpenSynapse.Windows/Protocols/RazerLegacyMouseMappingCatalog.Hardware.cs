namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateHardwareProducts()
    {
        // The two side inputs are scan sources rather than DKM.
        var orochi = RazerLegacyMouseWire.Inputs("five", "orochi");
        yield return new(0x0013, "Razer Orochi (Wired)", "CMappingP2", 4000, orochi, SupportsDpiClutch: false);
        yield return new(0x0014, "Razer Orochi (Bluetooth)", "CMappingP2", 2000, orochi, SupportsDpiClutch: false);
    }
}
