namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateStandardProducts()
    {
        var threeButtonMouse = RazerLegacyMouseWire.Inputs("three");
        var fiveButtonMouse = RazerLegacyMouseWire.Inputs("five");

        // Sources/defaults: each Configurator's Profiles/*.xml and UIXml/*/AssignButtons.xml.
        // DPI limits: UIXml/*/TweakPerformance.xml; clutch requires an existing mice.json GET/SET backend.
        yield return new(0x0020, "Razer Abyssus 1800 (Cyclosa Bundle)", "CMapping", 1800, threeButtonMouse);
        yield return new(0x002F, "Razer Imperator 2012", "CMapping", 6400,
            RazerLegacyMouseWire.Inputs("five", "imperator"));
        yield return new(0x0034, "Razer Taipan", "CMapping", 8200,
            RazerLegacyMouseWire.Inputs("five", "taipan"));
        yield return new(0x0035, "Razer Krait 2013", "CMapping", 6400, threeButtonMouse, SupportsDpiClutch: false);
        yield return new(0x0037, "Razer DeathAdder 2013", "CMapping", 6400, fiveButtonMouse);
        // The 1800 UI exposes only three buttons/wheel; its bundled profile has a mismatched PID and unverified DKM.
        yield return new(0x0038, "Razer DeathAdder 1800", "CMapping", 1800, threeButtonMouse);
        yield return new(0x0039, "Razer Orochi 2013", "CMappingOrochi2", 6400,
            RazerLegacyMouseWire.Inputs("five", "orochi2"));
        yield return new(0x003C, "Razer Abyssus 1800", "CMapping", 1800, threeButtonMouse, SupportsDpiClutch: false);
        yield return new(0x0042, "Razer Abyssus 2014", "CMapping", 3500, threeButtonMouse, SupportsDpiClutch: false);
    }
}
