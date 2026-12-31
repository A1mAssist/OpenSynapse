namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateNagaProducts()
    {
        // Common Driver 1.38.03: all nine product-table entries select CMapping, without the hardware-table flag.
        // Sources/defaults: the respective Configurator Profiles/*.xml; UIXml limits Hex to six keys per bank.
        var twelveKeys = RazerLegacyMouseWire.Inputs("five", "numbers", "numpad");
        var sixKeys = RazerLegacyMouseWire.Inputs("five", "hex", "hexNumpad");
        yield return new(0x0015, "Razer Naga", "CMapping", 5600, twelveKeys);
        yield return new(0x002E, "Razer Naga 2012", "CMapping", 5600, twelveKeys);
        yield return new(0x001F, "Razer Naga Epic", "CMapping", 5600, twelveKeys);
        yield return new(0x0021, "Razer Naga Epic Gaming Dock", "CMapping", 5600, twelveKeys, SupportsDpiClutch: false);
        yield return new(0x0036, "Razer Naga Hex", "CMapping", 5600, sixKeys);
        yield return new(0x0041, "Razer Naga Hex", "CMapping", 5600, sixKeys);
        yield return new(0x002A, "Razer Star Wars: The Old Republic Gaming Mouse", "CMapping", 5600, twelveKeys);
        yield return new(0x0031, "Razer Star Wars: The Old Republic Gaming Dock", "CMapping", 5600, twelveKeys, SupportsDpiClutch: false);
        // 2014 has no numpad bank. Its left tilt's INGAMEOVERLAY must remain native.
        yield return new(0x0040, "Razer Naga 2014", "CMapping", 8200,
            RazerLegacyMouseWire.Inputs("five", "numbers", "tilt"));
    }
}
