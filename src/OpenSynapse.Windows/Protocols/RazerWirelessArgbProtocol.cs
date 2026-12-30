using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// GlitterWireless ARGB frames (0F2C/0F2E). The bundle exposes three region ids
/// (26..28) and sends one 381-byte feature report per row:
/// [regionId, 04/84, row, row, start, end, RGB...].
/// </summary>
internal static class RazerWirelessArgbProtocol
{
    internal const int FeatureReportLength = RazerFeatureReport.Length;
    internal const int PortCount = 3;
    // The 381-byte report has room for 125 RGB triples, but 0F2C runtimeData
    // declares maxLedSupported:120 and that is the controller's LED ceiling.
    internal const int MaxColorsPerPort = 120;
    private static readonly HidRgbRowFrame Frame = ReadFrame();
    private static readonly PackJson CountDefinition = RazerArgbWireData.Wireless["counts"].Object("get", "set");
    private static readonly HidFeatureCommand GetLedCounts = ReadCountCommand("get");
    private static readonly HidFeatureCommand SetLedCounts = ReadCountCommand("set");

    internal static int ReportLength => Frame.Length;
    internal static byte CustomFrameEffectId => RazerArgbWireData.CustomFrameEffectId;

    private static HidRgbRowFrame ReadFrame()
    {
        var definition = RazerArgbWireData.Wireless["rows"];
        var frame = new HidRgbRowFrame(definition, MaxColorsPerPort);
        if (frame.PortCount != PortCount)
            throw definition.Error("port-count-mismatch");
        return frame;
    }

    private static HidFeatureCommand ReadCountCommand(string name)
    {
        var definition = CountDefinition[name];
        var command = HidFeatureCommand.Parse(definition);
        if (command.Size != 1 + (PortCount * 2))
            throw definition.Error("port-count-size-mismatch");
        return command;
    }

    // This dialect uses the same value as its row report ID and its control-payload region ID.
    private static byte RegionId(int port) => Frame.ReportId(port);

    internal static byte[] Create(int port, IReadOnlyList<RazerHidColor> colors) =>
        RazerArgbWireData.EncodeRow(Frame, port, colors);

    internal static byte[] CreateGetLedCounts(byte transactionId)
    {
        var payload = new byte[GetLedCounts.Size];
        payload[0] = PortCount;
        return RazerArgbWireData.CreateRequest(transactionId, GetLedCounts, payload);
    }

    internal static byte[] CreateSetLedCounts(
        byte transactionId,
        IReadOnlyList<int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        if (counts.Count != PortCount)
        {
            throw new ArgumentException(
                $"Wireless ARGB needs exactly {PortCount} LED counts.", nameof(counts));
        }

        var payload = new byte[SetLedCounts.Size];
        payload[0] = PortCount;
        for (var port = 0; port < PortCount; port++)
        {
            var count = counts[port];
            if (count is < 0 or > MaxColorsPerPort)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(counts),
                    count,
                    $"Wireless ARGB LED counts must be 0..{MaxColorsPerPort}.");
            }

            payload[1 + (port * 2)] = RegionId(port);
            payload[2 + (port * 2)] = (byte)count;
        }

        return RazerArgbWireData.CreateRequest(transactionId, SetLedCounts, payload);
    }

    internal static int[] ReadLedCounts(byte[] response) => ReadLedCounts(response.AsSpan());

    internal static int[] ReadLedCounts(ReadOnlySpan<byte> response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length != GetLedCounts.Size || data[0] != PortCount)
        {
            throw new InvalidDataException(
                "Wireless ARGB LED count response must describe exactly three ports.");
        }

        var counts = new int[PortCount];
        for (var port = 0; port < PortCount; port++)
        {
            var regionId = data[1 + (port * 2)];
            var expectedRegion = RegionId(port);
            if (regionId != expectedRegion)
            {
                throw new InvalidDataException(
                    $"Wireless ARGB LED count port {port} reported region {regionId}; " +
                    $"expected {expectedRegion}.");
            }

            var count = data[2 + (port * 2)];
            if (count > MaxColorsPerPort)
            {
                throw new InvalidDataException(
                    $"Wireless ARGB port {port} reported {count} LEDs; " +
                    $"maximum is {MaxColorsPerPort}.");
            }

            counts[port] = count;
        }

        return counts;
    }

    internal static void ValidateFrameCounts(
        IReadOnlyList<int> counts,
        IReadOnlyDictionary<int, IReadOnlyList<RazerHidColor>> frames)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(frames);
        if (counts.Count != PortCount)
        {
            throw new ArgumentException(
                $"Wireless ARGB needs exactly {PortCount} LED counts.", nameof(counts));
        }

        for (var port = 0; port < PortCount; port++)
        {
            var count = counts[port];
            if (count is < 0 or > MaxColorsPerPort)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(counts),
                    count,
                    $"Wireless ARGB LED counts must be 0..{MaxColorsPerPort}.");
            }

            if (count == 0)
            {
                continue;
            }

            if (!frames.TryGetValue(port, out var colors) || colors is null)
            {
                throw new ArgumentException(
                    $"Wireless ARGB port {port} needs a frame for its {count} LEDs.",
                    nameof(frames));
            }

            if (colors.Count != count)
            {
                throw new ArgumentException(
                    $"Wireless ARGB port {port} frame has {colors.Count} LEDs; " +
                    $"its layout declares {count}.",
                    nameof(frames));
            }
        }
    }
}
