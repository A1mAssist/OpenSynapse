using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Trusted profile, acceleration and wheel operations over the existing feature transport.</summary>
internal static class RazerMouseExtrasWire
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-mouse-extras").Object(
        "privateKeys", "alternateProfiles", "singleSlot", "profiles", "sensitivity", "scroll", "hapticore", "profileName", "curve", "wheel", "layouts", "chargeFlag");
    internal static readonly PackJson PrivateKeys = Definition["privateKeys"].Object(
        "waitMs", "modeTransaction", "driverMode", "normalMode", "stageKeys", "stageActions", "selection", "overrides");
    // Stored option indexes follow this order in the mapping editor.
    internal static readonly (string Name, byte Code, int Step, bool Wrap)[] StageActions = PrivateKeys["stageActions"].Array(4, 4)
        .Select(item =>
        {
            item.Object("name", "code", "step", "wrap");
            var step = item["step"].Integer(-1, 1);
            if (step == 0) throw item["step"].Error("invalid-direction");
            return (item["name"].Text(), item["code"].Byte(), step, item["wrap"].Boolean());
        }).ToArray();
    private static readonly HidIndexedDpiTable.Selection DefaultSelection = new(RazerFeatureReport.Operations, PrivateKeys["selection"]);
    private static readonly Dictionary<ushort, HidIndexedDpiTable.Selection> Selections = PrivateKeys["overrides"].Array(0, 32)
        .SelectMany(row =>
        {
            var rule = new HidIndexedDpiTable.Selection(RazerFeatureReport.Operations, row.Object("products", "selection")["selection"]);
            return row["products"].Array(1, 256).Select(pid => (Product: pid.HexId(), Rule: rule));
        }).ToDictionary(entry => entry.Product, entry => entry.Rule);
    internal static HidIndexedDpiTable.Selection Selection(ushort product) => Selections.GetValueOrDefault(product, DefaultSelection);

    internal static readonly HidCommandSet Profiles = new(Definition["profiles"], RazerFeatureReport.Frame);
    internal static readonly HidCommandSet Sensitivity = new(Definition["sensitivity"], RazerFeatureReport.Frame);
    internal static readonly HidCommandSet Scroll = new(Definition["scroll"], RazerFeatureReport.Frame);
    internal static readonly HidCommandSet Hapticore = new(Definition["hapticore"], RazerFeatureReport.Frame);

    private static readonly PackJson Layouts = Definition["layouts"].Object("single", "pair", "color", "name", "curve",
        "tick", "generator", "table", "point", "limits", "stages", "metadata", "idleBE", "dimBE", "gpu", "debounce", "tap",
        "indicators", "macroStorageBE");
    internal static readonly HidFieldLayout Idle = new(Layouts["idleBE"], 2);
    internal static readonly HidFieldLayout Dim = new(Layouts["dimBE"], 1, 1, 2, 1);
    internal static readonly HidFieldLayout Gpu = new(Layouts["gpu"], 1, 1, 1);
    internal static readonly HidFieldLayout Debounce = new(Layouts["debounce"], 1, 1, 1, 1, 1);
    internal static readonly HidFieldLayout Tap = new(Layouts["tap"], 1, 1, 1, 1);
    internal static readonly HidFieldLayout Indicators = new(Layouts["indicators"], 1, 1, 1);
    internal static readonly HidFieldLayout Storage = new(Layouts["macroStorageBE"], 2, 2, 2, 2, 2, 2, 2);
    internal static readonly HidFieldLayout Single = new(Layouts["single"], 1);
    internal static readonly HidFieldLayout Pair = new(Layouts["pair"], 1, 1);
    internal static readonly HidFieldLayout Color = new(Layouts["color"], 1, 1, 1, 1);
    internal static readonly HidFieldLayout Name = new(Layouts["name"], 1, 2, 2);
    internal static readonly HidFieldLayout Curve = new(Layouts["curve"], 1, 1, 1, 1, 1);
    internal static readonly HidFieldLayout Tick = new(Layouts["tick"], 1, 1, 1, 1, 4, 4, 4, 4, 4);
    internal static readonly HidFieldLayout Generator = new(Layouts["generator"], 1, 1, 1, 1, 4, 4, 4, 4, 2, 2, 2);
    internal static readonly HidFieldLayout Table = new(Layouts["table"], 1, 1, 1, 2, 2);
    internal static readonly HidFieldLayout Point = new(Layouts["point"], 4, 4);
    internal static readonly HidFieldLayout Limits = new(Layouts["limits"], 2, 2, 2);
    internal static readonly HidFieldLayout Stages = new(Layouts["stages"], 1, 1, 1);
    internal static readonly HidFieldLayout Metadata = new(Layouts["metadata"], 1, 1, 1, 1, 1, 1, 1, 1, 1, 12, 12);

    private static readonly int ChargeFlag = 1 << Definition["chargeFlag"].Integer(0, 7);

    internal static byte[] ChargePayload(byte level, bool enabled) =>
        Single.Payload((byte)((level & ~ChargeFlag) | (enabled ? ChargeFlag : 0)));

    internal static (byte Level, bool Enabled) ReadCharge(ReadOnlySpan<byte> data) =>
        ((byte)(data[Single[0]] & ~ChargeFlag), (data[Single[0]] & ChargeFlag) != 0);
}
