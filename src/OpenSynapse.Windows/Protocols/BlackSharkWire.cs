using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using Valkyrie = OpenSynapse.Windows.Protocols.RazerValkyrieHeadsetProtocol;

namespace OpenSynapse.Windows.Protocols;

// The host's channel catalog remains authoritative. This table only describes the
// dedicated BlackShark channel and identifies the V2 Odessa siblings to exclude.
internal static class BlackSharkWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-blackshark").Object("interface", "products",
        "sharedCommands", "commands", "deviceMode", "anc", "hyperSpeed", "gameChatMaximum", "speakerEq", "micPresets");
    private static readonly PackJson Endpoint = Data["interface"].Object("vendor", "usage", "pages", "nameContains", "fallbackName");
    internal static readonly ushort Vendor = Endpoint["vendor"].HexId(), Usage = Endpoint["usage"].HexId();
    internal static readonly ushort[] Pages = Endpoint["pages"].Array(1, 8).Select(x => x.HexId()).ToArray();
    internal static readonly string NameFragment = Endpoint["nameContains"].Text(), FallbackName = Endpoint["fallbackName"].Text();
    internal sealed record Product(ushort Id, string Name, bool Wired, int Priority, ushort? Profile, HashSet<string> Features);
    private static readonly PackJson Family = Data["products"];
    private static readonly Dictionary<string, Product> Products = Family.Element.EnumerateObject().ToDictionary(
        item => item.Name, item =>
        {
            var row = Family[item.Name].Object("pid", "name", "wired", "priority", "profile", "features");
            var features = row["features"].Array(1, 4).Select(x => x.Identifier()).ToHashSet();
            if (features.Any(x => x is not ("speaker-eq" or "mic-eq" or "hyper-speed" or "odessa")) ||
                features.Contains("odessa") && (features.Count != 1 || row.Has("profile")) ||
                features.Contains("speaker-eq") && !row.Has("profile")) throw row.Error("invalid-features");
            return new Product(row["pid"].HexId(), row["name"].Text(), row["wired"].Boolean(), row["priority"].Integer(0, 3),
                row.Has("profile") ? row["profile"].HexId() : null, features);
        });
    private static readonly Dictionary<ushort, Product> ById = Products.Values.ToDictionary(item => item.Id);
    private static readonly Dictionary<ushort, ushort> Receivers = Products.Values
        .Where(item => !item.Wired && item.Profile.HasValue).ToDictionary(item => item.Profile!.Value, item => item.Id);
    internal static ushort Id(string name) => Products[name].Id;
    internal static Product? Find(ushort pid) => ById.GetValueOrDefault(pid);
    internal static bool Supports(ushort pid, string feature) => Find(pid)?.Features.Contains(feature) == true;
    internal static ushort Receiver(ushort profile) => Receivers[profile];

    private static readonly PackJson Frame = RazerMxicWire.Data["valkyrie"];
    internal static readonly int Command = Valkyrie.CommandOffset, Payload = Command + 3,
        Direction = Frame["directionOffset"].Byte(), Size = Frame["sizeOffset"].Byte(),
        Status = Frame["statusOffset"].Byte(), Transaction = Frame["transactionOffset"].Byte(),
        Checksum = Frame["checksumOffset"].Byte();
    internal static readonly byte RequestCode = RazerMxicWire.Data["requestCode"].Byte();
    private static readonly byte ReplyCode = RazerMxicWire.Data["replyCode"].Byte();
    private static readonly Dictionary<string, (byte[] Request, byte[] Reply)> Commands = LoadCommands();
    private static readonly Dictionary<byte, byte[]> Replies = Commands.Values.ToDictionary(item => item.Request[0], item => item.Reply);
    private static readonly (int, int)[] Echo = [(Transaction, Transaction), (Command, Command)];

    private static Dictionary<string, (byte[] Request, byte[] Reply)> LoadCommands()
    {
        // Only the named subset of Valkyrie opcodes is valid on this channel.
        var commands = Data["sharedCommands"].Array(1, 256).Select(x => x.Identifier()).ToDictionary(
            name => name, name => (Request: RazerMxicWire.Request(name), Reply: RazerMxicWire.Header(name)));
        var extra = Data["commands"];
        foreach (var item in extra.Element.EnumerateObject())
        {
            var row = extra[item.Name].Object("id", "request", "reply");
            var id = row["id"].Byte();
            commands.Add(item.Name, ([id, RequestCode, row["request"].Byte()], [id, ReplyCode, row["reply"].Byte()]));
        }
        if (commands.Values.Any(item => item.Request[2] > Checksum - Payload || item.Reply[2] > Checksum - Payload))
            throw extra.Error("command-size");
        return commands;
    }

    internal static byte Opcode(string command) => Commands[command].Request[0];
    internal static byte[] Encode(string operation, bool wireless, ReadOnlySpan<byte> arguments = default)
    {
        var request = Commands[operation].Request;
        if (request[2] != arguments.Length) throw new ArgumentException("Incorrect BlackShark command length.", nameof(arguments));
        return Valkyrie.CreateRequest(request, arguments, direction: wireless ? Valkyrie.Forward : (byte)0);
    }

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> report) =>
        request.Length >= Valkyrie.ReportLength && report.Length >= Valkyrie.ReportLength &&
        HidReportExchange.MismatchedEcho(report, request, Echo) is null;

    internal static bool TryParse(ReadOnlySpan<byte> report, out BlackSharkV3ProResponse response)
    {
        response = default!;
        // The headset may not echo the length or CRC; use the bundle's reply table.
        if (report.Length < Valkyrie.ReportLength || !Replies.TryGetValue(report[Command], out var header) ||
            !Valkyrie.TryReadResponse(report, header, report[Transaction], out var status, out var data)) return false;
        response = new(status, report[Command], report[Command + 1], data);
        return true;
    }

    private static readonly PackJson Mode = Data["deviceMode"].Object("get", "set", "classOffset", "idOffset",
        "valueOffset", "dongleOffset", "dongleLengths", "dongleMaximum", "normal", "driver");
    internal static readonly byte Driver = Mode["driver"].Byte(), Normal = Mode["normal"].Byte();
    private static readonly HidFeatureCommand GetMode = HidFeatureCommand.Parse(Mode["get"]), SetMode = HidFeatureCommand.Parse(Mode["set"]);
    private static readonly int ClassOffset = Mode["classOffset"].Integer(1, Direction - 1),
        IdOffset = Mode["idOffset"].Integer(1, Direction - 1), ValueOffset = Mode["valueOffset"].Integer(Direction + 1, Checksum - 1),
        DongleOffset = Mode["dongleOffset"].Integer(ValueOffset + 1, Checksum - 1);
    private static readonly byte[] DongleLengths = Mode["dongleLengths"].Array(1, 8).Select(x => x.Byte()).ToArray();
    private static readonly byte DongleMaximum = Mode["dongleMaximum"].Byte();
    private static readonly (int, int)[] ModeEcho = [(ClassOffset, ClassOffset), (IdOffset, IdOffset)];

    internal static byte[] ModeRequest(byte? value = null)
    {
        var command = value.HasValue ? SetMode : GetMode;
        var report = new byte[Valkyrie.ReportLength];
        report[0] = Valkyrie.ReportId;
        report[Size] = command.Size;
        report[ClassOffset] = command.Class;
        report[IdOffset] = command.Id;
        if (value.HasValue) report[ValueOffset] = value.Value;
        Valkyrie.Address(report, Valkyrie.TransactionId, 0);
        return report;
    }

    internal static bool ModeMatches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> report) =>
        request.Length >= Valkyrie.ReportLength && report.Length >= Valkyrie.ReportLength &&
        report[0] == Valkyrie.ReportId && report[Transaction] == Valkyrie.TransactionId &&
        HidReportExchange.MismatchedEcho(report, request, ModeEcho) is null;

    // Wired firmware puts the mode directly in the length slot, unlike the dongle.
    internal static byte ReadMode(ReadOnlySpan<byte> report) =>
        report[DongleOffset] <= DongleMaximum && DongleLengths.Contains(report[ValueOffset])
            ? report[DongleOffset] : report[ValueOffset];

    private static readonly PackJson Anc = Data["anc"].Object("mode", "level", "minimum", "maximum", "ambient", "off");
    internal static readonly HidByteLookup AncModes = HidByteLookup.Parse(Anc["mode"], Commands["anc"].Reply[2], 0, 255),
        HyperSpeedModes = HidByteLookup.Parse(Data["hyperSpeed"], Commands["hyper-speed"].Reply[2], 0, 1);
    internal static readonly int AncMode = Anc["mode"]["offset"].Byte(),
        AncLevel = Anc["level"].Integer(0, Commands["anc"].Reply[2] - 1), AncMinimum = Anc["minimum"].Byte(),
        AncMaximum = Anc["maximum"].Integer(AncMinimum, 255), AmbientLevel = Anc["ambient"].Byte(), OffLevel = Anc["off"].Byte(),
        GameChatMaximum = Data["gameChatMaximum"].Byte();

    private static readonly PackJson Eq = Data["speakerEq"].Object("position", "enabled", "active", "cloudPreset", "custom",
        "empty", "curveStart", "batchBegin", "batchEnd");
    private static readonly int OrderSize = Commands["eq-order"].Reply[2];
    internal static readonly int Position = Eq["position"].Integer(0, OrderSize - 1), Enabled = Eq["enabled"].Integer(0, OrderSize - 1),
        Active = Eq["active"].Integer(0, OrderSize - 1), CloudPreset = Eq["cloudPreset"].Integer(0, OrderSize - 1),
        Custom = Eq["custom"].Integer(0, OrderSize - 1), CurveStart = Eq["curveStart"].Integer(1, Checksum - Payload);
    internal static readonly byte Empty = Eq["empty"].Byte(), BatchBegin = Eq["batchBegin"].Byte(), BatchEnd = Eq["batchEnd"].Byte();
    private static readonly Dictionary<byte, int[]> Presets = Data["micPresets"].Array(5, 5).ToDictionary(row =>
        row.Object("id", "levels")["id"].Byte(), row =>
        {
            var id = row["id"].Byte();
            if (!BlackSharkMicEqualizerSettings.IsKnownPreset(id)) throw row.Error("unknown-mic-preset");
            var count = id == BlackSharkMicEqualizerSettings.CustomPreset ? 0 : BlackSharkMicEqualizerSettings.BandCount;
            const int limit = BlackSharkMicEqualizerSettings.MaxGain;
            return row["levels"].Array(count, count).Select(x => x.Integer(-limit, limit)).ToArray();
        });
    internal static int[] Levels(byte preset) => Presets.TryGetValue(preset, out var levels)
        ? levels.ToArray() : throw new ArgumentOutOfRangeException(nameof(preset));

    static BlackSharkWire()
    {
        foreach (var product in Products.Values.Where(p => p.Profile.HasValue))
        {
            var profile = product.Profile!.Value;
            if (Find(profile) is not { Wired: true } || product.Wired != (product.Id == profile) || !Receivers.ContainsKey(profile))
                throw Family.Error("invalid-profile-pair");
        }
        if (Id("odessa-wireless") != BlackSharkV3ProProtocol.HyperSpeedWirelessProductId ||
            Id("odessa-usb") != BlackSharkV3ProProtocol.HyperSpeedUsbProductId)
            throw Family.Error("odessa-id-mismatch");
        if (new HashSet<int> { ClassOffset, IdOffset, Transaction, Size, Status }.Count != 5)
            throw Mode.Error("overlapping-header");
        if (AncMode == AncLevel || Commands["set-anc"].Request[2] != 2 || Commands["anc"].Reply[2] != 2 ||
            !AncModes.Entries.Select(x => x.Value).Order().SequenceEqual(Enum.GetValues<BlackSharkAncMode>().Select(x => (int)x)) ||
            !HyperSpeedModes.Entries.Select(x => x.Value).Order().SequenceEqual(Enum.GetValues<BlackSharkHyperSpeedMode>().Select(x => (int)x)))
            throw Data.Error("invalid-mode-map");
        if (new HashSet<int> { Position, Enabled, Active, CloudPreset, Custom }.Count != 5 ||
            OrderSize != Commands["set-eq-order"].Request[2] || CurveStart != Commands["eq-bands-with-profile"].Request[2] ||
            CurveStart + BlackSharkEqualizerSettings.BandCount != Commands["eq-bands-with-profile"].Reply[2] ||
            CurveStart + BlackSharkEqualizerSettings.BandCount != Commands["set-eq-bands-with-profile"].Request[2] ||
            Commands["mic-bands"].Reply[2] != BlackSharkMicEqualizerSettings.BandCount ||
            Commands["set-mic-bands"].Request[2] != BlackSharkMicEqualizerSettings.BandCount)
            throw Eq.Error("invalid-eq-layout");
    }
}
