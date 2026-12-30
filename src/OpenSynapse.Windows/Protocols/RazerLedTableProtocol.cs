using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerChromaWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// One class 0x03 RGB maximum response: led class, led id and the four byte maxima.
/// </summary>
public readonly record struct RazerLedRgbMaxValue(
    byte LedClass,
    byte LedId,
    byte MaxRed,
    byte MaxGreen,
    byte MaxBlue,
    byte MaxBrightness);

/// <summary>
/// The 80-byte class 0x03 color-table payload. The first three bytes are led class,
/// led id and the middleware's numOfColors; the remaining 77 bytes are passed through
/// byte-for-byte and zero-padded by the sender.
/// </summary>
/// <remarks>
/// The middleware does not encode an index or bit depth in this command:
/// <c>let s=[n,e,r,...a]; s.length&lt;i.yc[0]&amp;&amp;(s=s.concat(...new Uint8Array(i.yc[0]-s.length)))</c>.
/// Its getter labels <c>data[2]</c> <c>numOfColors</c> but slices
/// <c>colors:t.data.slice(3,t.data[2]+1)</c>, which is shorter than a count of RGB
/// entries; this type therefore keeps the whole 77-byte tail instead of reproducing
/// that slice.
/// </remarks>
public sealed record RazerLedColorTable(
    byte LedClass,
    byte LedId,
    byte ColorCount,
    byte[] ColorPayload);

/// <summary>
/// Four-byte class 0x03 sleep LED payload: led class, led id, on/off and duration.
/// The middleware validates only that all four values are numbers.
/// </summary>
public readonly record struct RazerSleepLedState(
    byte LedClass,
    byte LedId,
    byte LedOn,
    byte LedOnDuration);

/// <summary>
/// One entry of the class 0x0F chroma stripe response. The middleware maps pair
/// index <c>i</c> to region <c>26 + i</c> and reads the LED number from the pair's
/// second byte.
/// </summary>
public readonly record struct RazerChromaStripeLedNumber(
    int Index,
    int RegionId,
    byte LedNumber);

/// <summary>
/// Protocol 25 keyboard LED detail commands from the 028D BlackWidow V4 Pro,
/// 02A6 Huntsman V3 Pro and 02B3 BlackWidow V4 Pro 75% bundles.
/// </summary>
/// <remarks>
/// Command table and wrapper snippets from <c>rzDevice25</c>:
/// <c>Y=new Uint8Array([80,3,142])</c> / <c>Q=new Uint8Array([80,3,14])</c> for the
/// color table, <c>j=new Uint8Array([6,3,136])</c> / <c>$=new Uint8Array([6,3,8])</c>
/// for the RGB maxima, <c>yt=(new Uint8Array([4,3,161]),new Uint8Array([4,3,33]))</c>
/// for sleep, and <c>[1,15,136]</c> / <c>[1,15,8]</c>
/// for the chroma stripe count.
/// The same table also declares unused three-byte color-table pairs
/// <c>X=[3,3,143]</c> and <c>tt=[3,3,15]</c>; the wrappers resolve their exports to
/// the 80-byte tuples above, so those are the bytes sent.
/// The nearby <c>b=[80,3,137]</c> is the Get LED ID List tuple, not the RGB max pair;
/// the export map binds <c>k5</c>/<c>Yd</c> to the 6-byte <c>j</c>/<c>$</c>.
/// For the chroma stripe commands the table's first byte is only a hint: the wrapper
/// passes <c>1+2*n</c> as <c>packetSizeSet</c>, and <c>_createDataSend</c> writes that
/// value into the report's data-size byte before copying the payload.
/// </remarks>
public static class RazerLedTableProtocol
{
    public static byte LedCommandClass => Wire.GetColorTable.Class;
    public static byte ChromaCommandClass => GetStripe.Class;
    public static int ColorTableArgumentSize => Wire.GetColorTable.Size;
    public static int ColorTableHeaderSize => Wire.ColorTable.Size;
    public static int ColorPayloadSize => ColorTableArgumentSize - ColorTableHeaderSize;
    public static int RgbMaxArgumentSize => Wire.GetRgbMax.Size;
    public static int SleepArgumentSize => Wire.SetSleep.Size;

    // These are the ARGB count commands, not Force Chroma Control (0F:90/10).
    // Unlike the fixed three-port controller, this path declares header + stride * count.
    private static readonly PackJson Counts = RazerArgbWireData.Wireless["counts"].Object("get", "set");
    private static readonly HidFeatureCommand GetStripe = HidFeatureCommand.Parse(Counts["get"]),
        SetStripe = HidFeatureCommand.Parse(Counts["set"]);
    private static readonly PackJson Stripes = Wire.Stripes.Object("header", "count", "stride", "ledNumber", "baseRegion", "limit");
    public static int ChromaStripeCountSize { get; } = Stripes["header"].Integer(1, 79);
    public static int ChromaStripePairSize { get; } = Stripes["stride"].Integer(1, 80 - ChromaStripeCountSize);
    public static int ChromaStripeRegionIdBase { get; } = Stripes["baseRegion"].Byte();
    public static int MaxChromaStripeCount { get; } = Stripes["limit"].Integer(1, (80 - ChromaStripeCountSize) / ChromaStripePairSize);
    public static int MaxChromaStripeDataLength => ChromaStripePairSize * MaxChromaStripeCount;
    private static readonly int Count = Stripes["count"].Integer(0, ChromaStripeCountSize - 1),
        Number = Stripes["ledNumber"].Integer(0, ChromaStripePairSize - 1);

    static RazerLedTableProtocol()
    {
        if (Wire.GetColorTable.Size != Wire.SetColorTable.Size || ColorTableHeaderSize > ColorTableArgumentSize ||
            Wire.GetRgbMax.Size != Wire.SetRgbMax.Size || RgbMaxArgumentSize != Wire.RgbMax.Size || SleepArgumentSize != Wire.Sleep.Size)
            throw new InvalidDataException("LED table and payload sizes disagree.");
    }

    public static byte[] CreateGetColorTableRequest(byte transactionId, byte ledClass, byte ledId) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.GetColorTable, Wire.ColorTable.Encode(ledClass, ledId));

    public static byte[] CreateSetColorTableRequest(byte transactionId, RazerLedColorTable table)
    {
        if (table.ColorPayload.Length > ColorPayloadSize)
            throw new ArgumentOutOfRangeException(nameof(table), table.ColorPayload.Length,
                $"The color table carries at most {ColorPayloadSize} payload bytes.");
        var header = Wire.ColorTable.Encode(table.LedClass, table.LedId, table.ColorCount);
        return RazerFeatureReport.CreateRequest(transactionId, Wire.SetColorTable, [.. header, .. table.ColorPayload]);
    }

    public static RazerLedColorTable ParseColorTable(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var fields = Wire.ColorTable;
        var data = FixedArguments(response, request, Wire.GetColorTable.Size, "LED color table");
        return new(data[fields[0]], data[fields[1]], data[fields[2]], data[ColorTableHeaderSize..].ToArray());
    }

    public static byte[] CreateGetRgbMaxRequest(byte transactionId, byte ledClass, byte ledId) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.GetRgbMax, Wire.RgbMax.Encode(ledClass, ledId));

    public static byte[] CreateSetRgbMaxRequest(byte transactionId, RazerLedRgbMaxValue value) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.SetRgbMax,
            Wire.RgbMax.Encode(value.LedClass, value.LedId, value.MaxRed, value.MaxGreen, value.MaxBlue, value.MaxBrightness));

    public static RazerLedRgbMaxValue ParseRgbMax(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var fields = Wire.RgbMax;
        var data = FixedArguments(response, request, Wire.GetRgbMax.Size, "LED RGB maximum");
        return new(data[fields[0]], data[fields[1]], data[fields[2]], data[fields[3]], data[fields[4]], data[fields[5]]);
    }

    public static byte[] CreateSetSleepLedStateRequest(byte transactionId, RazerSleepLedState state) =>
        RazerFeatureReport.CreateRequest(transactionId, Wire.SetSleep,
            Wire.Sleep.Encode(state.LedClass, state.LedId, state.LedOn, state.LedOnDuration));

    public static RazerSleepLedState ParseSleepLedState(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var fields = Wire.Sleep;
        var data = FixedArguments(response, request, Wire.SetSleep.Size, "Sleep LED state");
        return new(data[fields[0]], data[fields[1]], data[fields[2]], data[fields[3]]);
    }

    public static byte[] CreateGetChromaStripeLedNumberRequest(byte transactionId, byte ledCount) =>
        StripeRequest(transactionId, GetStripe, ledCount, []);

    public static byte[] CreateSetChromaStripeLedNumberRequest(byte transactionId, byte ledCount, ReadOnlySpan<byte> stripeData) =>
        StripeRequest(transactionId, SetStripe, ledCount, stripeData);

    private static byte[] StripeRequest(byte transactionId, HidFeatureCommand command, byte ledCount, ReadOnlySpan<byte> stripeData)
    {
        if (ledCount > MaxChromaStripeCount) throw new ArgumentOutOfRangeException(nameof(ledCount));
        var dataSize = ChromaStripePairSize * ledCount;
        if (stripeData.Length > dataSize) throw new ArgumentOutOfRangeException(nameof(stripeData));
        var arguments = new byte[ChromaStripeCountSize + dataSize];
        arguments[Count] = ledCount;
        stripeData.CopyTo(arguments.AsSpan(ChromaStripeCountSize));
        return RazerFeatureReport.CreateRequest(transactionId, command with { Size = (byte)arguments.Length }, arguments);
    }

    public static IReadOnlyList<RazerChromaStripeLedNumber> ParseChromaStripeLedNumbers(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        // Stripe reads match the exact transaction and normal CRC, unlike the fixed-size table parsers.
        if (!RazerFeatureReport.Matches(request, response) || !RazerFeatureReport.IsAcceptedStatus(response[1]))
            throw new InvalidOperationException("Chroma stripe LED numbers returned an invalid or out-of-order feature report.");

        var data = response[RazerFeatureReport.ArgumentsOffset..];
        var count = data[Count];
        if (count > MaxChromaStripeCount || response[RazerFeatureReport.DataSizeOffset] != ChromaStripeCountSize + ChromaStripePairSize * count)
            throw new InvalidOperationException($"Chroma stripe response declares {count} entries.");

        var entries = new RazerChromaStripeLedNumber[count];
        for (var index = 0; index < entries.Length; index++)
        {
            var offset = ChromaStripeCountSize + index * ChromaStripePairSize;
            entries[index] = new(index, ChromaStripeRegionIdBase + index, data[offset + Number]);
        }
        return entries;
    }

    private static ReadOnlySpan<byte> FixedArguments(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte size,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, size))
        {
            throw new InvalidOperationException(
                $"{feature} returned an invalid or out-of-order feature report.");
        }

        return response.Slice(RazerFeatureReport.ArgumentsOffset, size);
    }
}
