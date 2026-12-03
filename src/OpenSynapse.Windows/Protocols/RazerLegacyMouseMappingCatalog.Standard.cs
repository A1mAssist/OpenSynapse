using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerLegacyMouseMappingCatalog
{
    private static IEnumerable<RazerLegacyMouseMappingProduct> CreateStandardProducts()
    {
        RazerLegacyMouseMappingInput[] threeButtonMouse =
        [
            Mouse(1), Mouse(2), Mouse(3), Mouse(9), Mouse(10),
        ];
        RazerLegacyMouseMappingInput[] fiveButtonMouse =
        [
            Mouse(1), Mouse(2), Mouse(3), Mouse(4), Mouse(5), Mouse(9), Mouse(10),
        ];

        // Sources/defaults: each Configurator's Profiles/*.xml and UIXml/*/AssignButtons.xml.
        // DPI limits: UIXml/*/TweakPerformance.xml; clutch requires an existing mice.json GET/SET backend.
        yield return new(0x0020, "Razer Abyssus 1800 (Cyclosa Bundle)", "CMapping", 1800, threeButtonMouse);
        yield return new(0x002F, "Razer Imperator 2012", "CMapping", 6400,
        [
            .. fiveButtonMouse,
            // ConfigNative: XML 0B/0C -> internal 8/9 -> native Mouse 10/11, not DKM.
            new(11, 1, 10, RazerHidMappingFunctions.Dpi, [1]),
            new(12, 1, 11, RazerHidMappingFunctions.Dpi, [2]),
        ]);
        yield return new(0x0034, "Razer Taipan", "CMapping", 8200,
        [
            .. fiveButtonMouse,
            new(0x20, 5, 0x20, RazerHidMappingFunctions.Dpi, [1]),
            new(0x21, 5, 0x21, RazerHidMappingFunctions.Dpi, [2]),
            new(0x22, 5, 0x22, RazerHidMappingFunctions.ButtonCode, [4]),
            new(0x23, 5, 0x23, RazerHidMappingFunctions.ButtonCode, [5]),
        ]);
        yield return new(0x0035, "Razer Krait 2013", "CMapping", 6400, threeButtonMouse, SupportsDpiClutch: false);
        yield return new(0x0037, "Razer DeathAdder 2013", "CMapping", 6400, fiveButtonMouse);
        // The 1800 UI exposes only three buttons/wheel; its bundled profile has a mismatched PID and unverified DKM.
        yield return new(0x0038, "Razer DeathAdder 1800", "CMapping", 1800, threeButtonMouse);
        yield return new(0x0039, "Razer Orochi 2013", "CMappingOrochi2", 6400,
        [
            .. fiveButtonMouse,
            // CMappingOrochi2 converts its Mouse 6/7 facade to raw DKM 32/33; defaults are down/up.
            new(0x20, 5, 0x20, RazerHidMappingFunctions.Dpi, [2]),
            new(0x21, 5, 0x21, RazerHidMappingFunctions.Dpi, [1]),
        ]);
        yield return new(0x003C, "Razer Abyssus 1800", "CMapping", 1800, threeButtonMouse, SupportsDpiClutch: false);
        yield return new(0x0042, "Razer Abyssus 2014", "CMapping", 3500, threeButtonMouse, SupportsDpiClutch: false);

        static RazerLegacyMouseMappingInput Mouse(byte button) => new(button, 1,
            button switch { 9 => 8u, 10 => 9u, _ => button }, RazerHidMappingFunctions.ButtonCode, [button]);
    }
}
