using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Protocol 25 audio devices that use a 64/65-byte feature report instead of the
/// legacy 91-byte report. The envelope keeps the same byte offsets; only the report
/// length, report id and checksum position change.
/// </summary>
internal static class RazerProtocol25FeatureProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-protocol25").Object(
        "frame", "variants", "products", "noa", "carol", "status", "exchange", "carolSelectorEcho", "commands");
    internal static readonly HidShortFeatureFrame Frame = new(Definition["frame"], RazerFeatureReport.Length);
    private static readonly Dictionary<string, HidShortFeatureFrame.Variant> Variants = Definition["variants"].Element
        .EnumerateObject().ToDictionary(x => x.Name, x => Frame.ParseVariant(Definition["variants"][x.Name]));
    internal static readonly HidShortFeatureFrame.Variant Standard = Variants["standard"];
    private static readonly Dictionary<ushort, Product> Products = TrustedHidData.Products(Definition["products"], ParseProduct);
    private static readonly PackJson Noa = Definition["noa"].Object("radiusDb", "maximum");
    private static readonly int RadiusDb = Noa["radiusDb"].Integer(1, 127), Maximum = Noa["maximum"].Integer(1, 255);
    internal static readonly PackJson Carol = Definition["carol"];
    private static readonly HidCommandSet Commands = new(Definition["commands"], RazerFeatureReport.Frame);
    internal static readonly PackJson Status = Definition["status"];
    internal static readonly HidFeaturePlan Exchange = new(Definition["exchange"], Frame, Status, new(
        "A protocol-25 audio request must be 64 or 65 bytes.", "Could not open the protocol-25 audio feature channel.",
        "Protocol-25 audio feature write failed.", "Protocol-25 audio feature read failed.",
        "The audio channel is still occupied by a pending HID call.",
        "The audio device did not return a matching protocol-25 response.",
        "The audio device does not support this command.", "Protocol-25 audio command"));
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

    private static Product ParseProduct(PackJson entry)
    {
        entry.Object("ids", "variant", "eq", "power", "bass", "mic", "micVolume", "audioInput");
        bool Has(string key) => entry.Has(key) && entry[key].Boolean();
        var variant = entry.Has("variant") ? Variants[entry["variant"].Identifier()] : Standard;
        var eq = entry.Has("eq") ? entry["eq"].Identifier() : null;
        var power = entry.Has("power") ? entry["power"].Identifier() : null;
        if (eq is not (null or "noa" or "carol" or "eight") || power is not (null or "battery" or "external") ||
            (eq == "carol") != (power != null)) throw entry.Error("unsupported-audio-profile");
        return new(variant, eq, power, Has("bass"), Has("mic"), Has("micVolume"), Has("audioInput"));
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
        Exchange.Matches(request, response);

    internal static bool TryReadPayload(ReadOnlySpan<byte> response, out ReadOnlySpan<byte> payload) =>
        Frame.TryReadPayload(response, out payload);

    internal static FeatureReplyDisposition Disposition(ReadOnlySpan<byte> response) =>
        Exchange.Disposition(response);

    internal static bool MatchesCarolSelector(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        (request[CarolClassOffset] != CarolWholeClass &&
            (request[CarolClassOffset] != CarolSubsetClass || !CarolSelectorCommands.Contains(request[CarolCommandOffset]))) ||
        response[CarolSelectorOffset] == request[CarolSelectorOffset];

    internal static bool IsStandardReport(ReadOnlySpan<byte> response) =>
        response.Length == Standard.Length && response[0] == Standard.ReportId;

    private static HidShortFeatureFrame.Variant VariantFor(ushort productId) =>
        Products.TryGetValue(productId, out var product) ? product.Variant : Standard;
}
