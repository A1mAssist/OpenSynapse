using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateNagaProducts()
    {
        // Common Driver 1.38.03: all nine product-table entries select CMapping, without the hardware-table flag.
        // Sources/defaults: the respective Configurator Profiles/*.xml; UIXml limits Hex to six keys per bank.
        var twelveKeys = Inputs(12, includeNumpad: true);
        var sixKeys = Inputs(6, includeNumpad: true);
        yield return new(0x0015, "Razer Naga", "CMapping", 5600, twelveKeys);
        yield return new(0x002E, "Razer Naga 2012", "CMapping", 5600, twelveKeys);
        yield return new(0x001F, "Razer Naga Epic", "CMapping", 5600, twelveKeys);
        yield return new(0x0021, "Razer Naga Epic Gaming Dock", "CMapping", 5600, twelveKeys, SupportsDpiClutch: false);
        yield return new(0x0036, "Razer Naga Hex", "CMapping", 5600, sixKeys);
        yield return new(0x0041, "Razer Naga Hex", "CMapping", 5600, sixKeys);
        yield return new(0x002A, "Razer Star Wars: The Old Republic Gaming Mouse", "CMapping", 5600, twelveKeys);
        yield return new(0x0031, "Razer Star Wars: The Old Republic Gaming Dock", "CMapping", 5600, twelveKeys, SupportsDpiClutch: false);
        yield return new(0x0040, "Razer Naga 2014", "CMapping", 8200,
        [
            .. Inputs(12, includeNumpad: false),
            // XML 06/07 -> internal 6/7 -> Mouse sources 6/7 (ConfigNative 1009AB80).
            // The left tilt's INGAMEOVERLAY has no software action; releasing ownership preserves it.
            new(0x34, 1, 6, RazerLegacyMouseMappingProtocol.PreservedNativeFunction, []),
            new(0x35, 1, 7, RazerHidMappingFunctions.KeyCode, [0, 0x53]),
        ]);

        static RazerLegacyMouseMappingInput[] Inputs(int sideKeys, bool includeNumpad)
        {
            // Physical 1..12 follows the existing Naga twelve-key plate's column-major UI numbering.
            byte[] numberIds = sideKeys == 6
                ? [0x50, 0x51, 0x52, 0x53, 0x54, 0x55]
                : [0x40, 0x43, 0x46, 0x49, 0x41, 0x44, 0x47, 0x4A, 0x42, 0x45, 0x48, 0x4B];
            byte[] numberUsages = [0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x2D, 0x2E];
            byte[] numpadScans = [0x4F, 0x50, 0x51, 0x4B, 0x4C, 0x4D, 0x47, 0x48, 0x49, 0x52, 0x4A, 0x4E];
            byte[] numpadUsages = [0x59, 0x5A, 0x5B, 0x5C, 0x5D, 0x5E, 0x5F, 0x60, 0x61, 0x62, 0x56, 0x57];
            List<RazerLegacyMouseMappingInput> inputs = [];
            foreach (var button in new byte[] { 1, 2, 3, 4, 5, 9, 10 })
                inputs.Add(new(button, 1, button switch { 9 => 8u, 10 => 9u, _ => button },
                    RazerHidMappingFunctions.ButtonCode, [button]));
            for (var index = 0; index < sideKeys; index++)
                inputs.Add(new(numberIds[index], 2, (uint)(index + 2), RazerHidMappingFunctions.KeyCode, [0, numberUsages[index]]));
            // The physical 123/Num switch changes scan sources, so both banks need distinct UI identities.
            if (includeNumpad)
                for (var index = 0; index < sideKeys; index++)
                    inputs.Add(new((byte)(0x70 + index), 2, numpadScans[index],
                        RazerHidMappingFunctions.KeyCode, [0, numpadUsages[index]]));
            return inputs.ToArray();
        }
    }
}
