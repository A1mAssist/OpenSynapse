using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateDeathAdderProducts()
    {
        // Common Driver 1.38.03: 1009A590/1009D7C0 select CMapping (vtable 100322D8);
        // 10080400 sets its extended flags to zero, so the XInput table branch is never used.
        // The three Configurator 1.11.02 profiles expose five buttons and both wheel directions.
        RazerLegacyMouseMappingInput[] inputs =
        [
            .. new byte[] { 1, 2, 3, 4, 5, 9, 10 }.Select(button => new RazerLegacyMouseMappingInput(
                button, 1, button switch { 9 => 8u, 10 => 9u, _ => button },
                RazerHidMappingFunctions.ButtonCode, [button])),
        ];
        // Their legacy DPI transport is not exposed by the current HID backend.
        yield return new(0x0007, "Razer DeathAdder", "CMapping", 1800, inputs, SupportsDpiClutch: false);
        yield return new(0x0016, "Razer DeathAdder 3.5G", "CMapping", 3500, inputs, SupportsDpiClutch: false);
        yield return new(0x0029, "Razer DeathAdder 3.5G Black", "CMapping", 3500, inputs, SupportsDpiClutch: false);
    }
}
