using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum FeatureReplyDisposition { Success, ReadAgain, SendAgain, Unsupported, Failed }

/// <summary>
/// Protocol 25 audio devices that use a 64/65-byte feature report instead of the
/// legacy 91-byte report. The envelope keeps the same byte offsets; only the report
/// length, report id and checksum position change.
/// </summary>
internal static class RazerProtocol25FeatureProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-protocol25").Object(
        "frame", "variants", "products", "noa", "carol", "status", "carolSelectorEcho", "commands");
    private static readonly HidShortFeatureFrame Frame = new(Definition["frame"], RazerFeatureReport.Length);
    private static readonly Dictionary<string, HidShortFeatureFrame.Variant> Variants = Definition["variants"].Element
        .EnumerateObject().ToDictionary(x => x.Name, x => Frame.ParseVariant(Definition["variants"][x.Name]));
    private static readonly HidShortFeatureFrame.Variant Standard = Variants["standard"];
    private static readonly Dictionary<ushort, Product> Products = LoadProducts();
    private static readonly PackJson Noa = Definition["noa"].Object("radiusDb", "maximum");
    private static readonly int RadiusDb = Noa["radiusDb"].Integer(1, 127), Maximum = Noa["maximum"].Integer(1, 255);
    internal static readonly PackJson Carol = Definition["carol"];
    private static readonly HidCommandSet Commands = new(Definition["commands"]);
    private static readonly PackJson Status = Definition["status"].Object("offset", "success", "readAgain", "sendAgain", "unsupported");
    private static readonly int StatusOffset = Status["offset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly Dictionary<byte, FeatureReplyDisposition> Statuses = LoadStatuses();
    private static readonly PackJson CarolSelector = Definition["carolSelectorEcho"].Object(
        "classOffset", "commandOffset", "selectorOffset", "wholeClass", "subsetClass", "commands");
    private static readonly int CarolClassOffset = CarolSelector["classOffset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly int CarolCommandOffset = CarolSelector["commandOffset"].Integer(1, RazerFeatureReport.ArgumentsOffset - 1);
    private static readonly int CarolSelectorOffset = CarolSelector["selectorOffset"].Integer(1, Standard.Length - 3);
    private static readonly byte CarolWholeClass = CarolSelector["wholeClass"].Byte();
    private static readonly byte CarolSubsetClass = CarolSelector["subsetClass"].Byte();
    private static readonly HashSet<byte> CarolSelectorCommands = CarolSelector["commands"].Array(1, 256).Select(x => x.Byte()).ToHashSet();

    internal static byte ReportIdFor(ushort productId) => VariantFor(productId).ReportId;

    internal static int ReportLengthFor(ushort productId) => VariantFor(productId).Length;

    internal static bool AcceptsLength(int length) => Frame.AcceptsLength(length);

    internal static HidFeatureCommand Command(string name) => Commands[name];

    internal static byte[] CreateCommand(byte transactionId, string name, params byte[] arguments) =>
        Commands.Request(transactionId, name, arguments);

    private readonly record struct Product(HidShortFeatureFrame.Variant Variant, string? Eq, string? Power,
        bool Bass, bool Mic, bool MicVolume, bool AudioInput);

    private static Dictionary<ushort, Product> LoadProducts()
    {
        var products = new Dictionary<ushort, Product>();
        foreach (var entry in Definition["products"].Array(1, 256))
        {
            entry.Object("ids", "variant", "eq", "power", "bass", "mic", "micVolume", "audioInput");
            bool Has(string key) => entry.Has(key) && entry[key].Boolean();
            var variant = entry.Has("variant") ? Variants[entry["variant"].Identifier()] : Standard;
            var eq = entry.Has("eq") ? entry["eq"].Identifier() : null;
            var power = entry.Has("power") ? entry["power"].Identifier() : null;
            if (eq is not (null or "noa" or "carol" or "eight") || power is not (null or "battery" or "external") ||
                (eq == "carol") != (power != null)) throw entry.Error("unsupported-audio-profile");
            var product = new Product(variant, eq, power, Has("bass"), Has("mic"), Has("micVolume"), Has("audioInput"));
            foreach (var id in entry["ids"].Array(1, 256))
                if (!products.TryAdd(id.HexId(), product)) throw id.Error("duplicate-product");
        }
        return products;
    }

    private static Product For(ushort id) => Products.GetValueOrDefault(id);
    internal static bool UsesTenBandEqualizer(ushort productId) => For(productId).Eq is "noa" or "carol";
    internal static bool SupportsHidEqualizer(ushort productId) => For(productId).Eq is not null;
    internal static bool SupportsHidBass(ushort productId) => For(productId).Bass;
    internal static bool SupportsHidMicrophone(ushort productId) => For(productId).Mic;
    internal static bool SupportsHidMicVolume(ushort productId) => For(productId).MicVolume;
    internal static bool SupportsHidAudioInput(ushort productId) => For(productId).AudioInput;
    internal static bool UsesNoaEqualizer(ushort productId) => For(productId).Eq == "noa";
    internal static string? CarolPower(ushort productId) => For(productId).Power;

    // Noa uses a percentage scale: 50 is flat. Match the middleware's floor/ceil pair.
    internal static byte EncodeNoaEqBand(double decibels) => double.IsFinite(decibels)
        ? (byte)Math.Floor((Math.Clamp(decibels, -RadiusDb, RadiusDb) + RadiusDb) * Maximum / (2 * RadiusDb))
        : throw new ArgumentOutOfRangeException(nameof(decibels));

    internal static double DecodeNoaEqBand(byte level) => level <= Maximum
        ? Math.Ceiling(level * (2d * RadiusDb) / Maximum - RadiusDb)
        : throw new InvalidDataException($"Invalid Noa EQ level: {level}.");

    internal static byte[] CreateRequest(ushort productId, byte[] report91)
    {
        ArgumentNullException.ThrowIfNull(report91);
        return Frame.Encode(VariantFor(productId), report91);
    }

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        Frame.Matches(request, response);

    internal static bool TryReadPayload(ReadOnlySpan<byte> response, out ReadOnlySpan<byte> payload) =>
        Frame.TryReadPayload(response, out payload);

    internal static byte GetStatus(ReadOnlySpan<byte> response) => response[StatusOffset];

    internal static FeatureReplyDisposition Disposition(ReadOnlySpan<byte> response) =>
        Statuses.GetValueOrDefault(GetStatus(response), FeatureReplyDisposition.Failed);

    internal static bool MatchesCarolSelector(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        (request[CarolClassOffset] != CarolWholeClass &&
            (request[CarolClassOffset] != CarolSubsetClass || !CarolSelectorCommands.Contains(request[CarolCommandOffset]))) ||
        response[CarolSelectorOffset] == request[CarolSelectorOffset];

    internal static bool IsStandardReport(ReadOnlySpan<byte> response) =>
        response.Length == Standard.Length && response[0] == Standard.ReportId;

    private static HidShortFeatureFrame.Variant VariantFor(ushort productId) =>
        Products.TryGetValue(productId, out var product) ? product.Variant : Standard;

    private static Dictionary<byte, FeatureReplyDisposition> LoadStatuses()
    {
        var statuses = new Dictionary<byte, FeatureReplyDisposition>
        {
            [Status["success"].Byte()] = FeatureReplyDisposition.Success,
        };
        statuses.Add(Status["unsupported"].Byte(), FeatureReplyDisposition.Unsupported);
        foreach (var code in Status["readAgain"].Array(1, 256)) statuses.Add(code.Byte(), FeatureReplyDisposition.ReadAgain);
        foreach (var code in Status["sendAgain"].Array(1, 256)) statuses.Add(code.Byte(), FeatureReplyDisposition.SendAgain);
        return statuses;
    }
}
