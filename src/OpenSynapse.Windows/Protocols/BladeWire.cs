using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class BladeWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-blade").Object(
        "transactions", "sessionReportId", "matrix", "keyInput", "commands", "adapterWatts", "powerBits", "selectors", "display");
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

    internal static class KeyInput
    {
        private static readonly PackJson Layout = Data["keyInput"].Object("manifest", "reportId", "keysOffset", "padding", "positions");
        private static readonly byte Id = Layout["reportId"].Byte(), Padding = Layout["padding"].Byte();
        private static readonly int Offset = Layout["keysOffset"].Integer(1, 255);

        // Preserve the public report ID contract and the single, built-in source of raw events.
        static KeyInput()
        {
            if (Id != BladeRazerKeyReportDecoder.ReportId) throw Layout.Error("unexpected-key-report");
        }

        internal static string DeviceFragment()
        {
            var id = Layout["manifest"].Identifier();
            var source = RazerDeviceRegistry.BuiltIn.Manifests.Single(device => device.Id == id);
            return $"VID_{source.VendorId:X4}&PID_{source.ProductIds.Single():X4}";
        }

        internal static IReadOnlyDictionary<byte, (int Row, int Column)> Positions(int rows, int columns)
        {
            var positions = new Dictionary<byte, (int, int)>();
            foreach (var key in Layout["positions"].Array(1, 255))
            {
                key.Object("key", "row", "column");
                var code = key["key"].Byte();
                if (code == Padding || !positions.TryAdd(code, (key["row"].Integer(0, rows - 1), key["column"].Integer(0, columns - 1))))
                    throw key.Error("invalid-or-duplicate-key");
            }
            return positions;
        }

        // Lighting treats an ID-only report as all keys released. Mapping ignores missing payloads.
        internal static HashSet<byte>? Read(ReadOnlySpan<byte> report, bool acceptEmpty)
        {
            if (report.Length < Offset || report[0] != Id || !acceptEmpty && report.Length == Offset) return null;
            var keys = new HashSet<byte>();
            foreach (var key in report[Offset..])
                if (key != Padding) keys.Add(key);
            return keys;
        }
    }

    internal static class Matrix
    {
        internal const string Starlight = "blade-starlight";
        private static readonly PackJson Settings = Data["matrix"].Object("waitMs", "replayDelayMs");
        private static readonly HidFeatureFrame Frame = RazerFeatureReport.Frame;
        private static readonly RazerMatrixWire.Packet Prepared = RazerMatrixWire.Standard.Encode(Starlight);
        private static readonly byte MinimumBrightness = Command(CapabilityIds.KeyboardBrightnessGet).Size;
        internal static readonly byte Transaction = Frame.WildcardTransaction ?? throw Settings.Error("missing-wildcard");
        internal static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(Settings["waitMs"].Integer(1, 100));
        internal static readonly TimeSpan ReplayDelay = TimeSpan.FromMilliseconds(Settings["replayDelayMs"].Integer(1, 1000));

        // This is a path probe, not a brightness decoder. Longer replies are valid on other dialects.
        internal static bool HasBrightness(ReadOnlySpan<byte> response) => response[Frame.SizeOffset] >= MinimumBrightness;

        internal readonly record struct Request(byte Transaction, HidFeatureCommand Command,
            ReadOnlyMemory<byte> Arguments, bool Prepared, bool ReplayOnMismatch);

        internal static Request Describe(byte[] report)
        {
            var command = new HidFeatureCommand(report[Frame.SizeOffset], report[Frame.ClassOffset], report[Frame.IdOffset]);
            var arguments = report.AsMemory(Frame.PayloadOffset, command.Size);
            var prepared = command == Prepared.Command && arguments.Span[0] == Prepared.Payload[0];
            // The controller may reopen only for standard effects and rows, never the engine gate or mode writes.
            bool Matches(HidFeatureCommand operation) => command.Class == operation.Class && command.Id == operation.Id;
            return new(report[Frame.TransactionOffset], command, arguments, prepared,
                Matches(Prepared.Command) || Matches(RazerMatrixWire.StandardRow.Command));
        }
    }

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
