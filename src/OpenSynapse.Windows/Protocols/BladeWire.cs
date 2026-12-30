using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class BladeWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-blade").Object(
        "transactions", "sessionReportId", "commands", "adapterWatts", "powerBits", "selectors", "display");
    private static readonly PackJson Transactions = Data["transactions"].Object("default", "policy", "logo", "lighting");
    private static readonly PackJson Extra = Data["commands"].Object("layout", "powerSupply", "panelUi", "audioMute");
    internal static readonly byte Transaction = Transactions["default"].Byte(), Policy = Transactions["policy"].Byte(),
        Logo = Transactions["logo"].Byte(), Lighting = Transactions["lighting"].Byte(), ReportId = Data["sessionReportId"].Byte();
    internal static readonly HidFeatureCommand Layout = HidFeatureCommand.Parse(Extra["layout"]),
        Supply = HidFeatureCommand.Parse(Extra["powerSupply"]), PanelUi = HidFeatureCommand.Parse(Extra["panelUi"]),
        AudioMute = HidFeatureCommand.Parse(Extra["audioMute"]), Handshake = RazerHidStandardProtocol.Command("firmware");
    internal static readonly PackJson Selectors = Data["selectors"].Object("logo", "touchpad", "store", "keyboard", "vcLed", "waveRight");
    internal static readonly int?[] Watts = Data["adapterWatts"].Array(1, 256)
        .Select(v => v.Element.ValueKind == System.Text.Json.JsonValueKind.Null ? (int?)null : v.Integer(0, 1000)).ToArray();
    internal static readonly PackJson Power = Data["powerBits"].Object("boost", "maxFan", "fullCharge", "localDimming");
    private static readonly PackJson Display = Data["display"].Object("selector", "value", "uiMask", "vgaBits", "skuBits");
    internal static readonly byte Selector = Display["selector"].Byte(), UiMask = Display["uiMask"].Byte();
    internal static readonly int Value = Display["value"].Integer(0, 1);
    internal static readonly byte[] Vga = Bits(Display["vgaBits"].Array(4, 4)), Sku = Bits(Display["skuBits"].Array(3, 3));

    internal static HidFeatureCommand Command(string capability) => RazerDeviceRegistry.Command("blade-710", capability);
    internal static HidFeatureCommand Chroma(string capability) => RazerDeviceRegistry.Command("blade-671", capability);

    internal static byte[] DisplayPayload(byte value = 0)
    {
        var payload = new byte[2];
        payload[1 - Value] = Selector;
        payload[Value] = value;
        return payload;
    }

    internal static byte[] Bits(params PackJson[] fields)
    {
        var bits = fields.Select(v => v.Byte()).ToArray();
        if (bits.Distinct().Count() != bits.Length || bits.Any(b => !System.Numerics.BitOperations.IsPow2(b)))
            throw fields[0].Error("expected distinct single-bit masks");
        return bits;
    }
}
