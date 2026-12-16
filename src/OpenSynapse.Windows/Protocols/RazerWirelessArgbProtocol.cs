namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// GlitterWireless ARGB frames (0F2C/0F2E). The bundle exposes three region ids
/// (26..28) and sends one 381-byte feature report per row:
/// [regionId, 04/84, row, row, start, end, RGB...].
/// </summary>
internal static class RazerWirelessArgbProtocol
{
    internal const int ReportLength = 381;
    internal const int FeatureReportLength = 91;
    internal const int PortCount = 3;
    // The 381-byte report has room for 125 RGB triples, but 0F2C runtimeData
    // declares maxLedSupported:120 and that is the controller's LED ceiling.
    internal const int MaxColorsPerPort = 120;
    internal const byte FirstRegionId = 26;
    internal const byte CustomFrameEffectId = 8;
    internal const byte GetLedCountCommand = 0x88;
    internal const byte SetLedCountCommand = 0x08;

    internal static byte RegionId(int port)
    {
        if ((uint)port >= PortCount)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Wireless ARGB port must be 0..2.");
        }

        return (byte)(FirstRegionId + port);
    }

    internal static byte[] Create(int port, IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var regionId = RegionId(port);
        if (colors.Count is 0 or > MaxColorsPerPort)
        {
            throw new ArgumentOutOfRangeException(
                nameof(colors),
                $"Wireless ARGB frames need 1..{MaxColorsPerPort} colors.");
        }

        var frame = new byte[ReportLength];
        frame[0] = regionId;
        frame[1] = port == PortCount - 1 ? (byte)0x84 : (byte)0x04;
        frame[2] = (byte)port;
        frame[3] = (byte)port;
        frame[4] = 0;
        frame[5] = (byte)(colors.Count - 1);
        for (var index = 0; index < colors.Count; index++)
        {
            frame[6 + (index * 3)] = colors[index].Red;
            frame[7 + (index * 3)] = colors[index].Green;
            frame[8 + (index * 3)] = colors[index].Blue;
        }

        return frame;
    }

    internal static byte[] CreateGetLedCounts(byte transactionId) =>
        RazerFeatureReport.CreateRequest(
            transactionId,
            1 + (PortCount * 2),
            RazerLegacyChromaProtocol.CommandClass,
            GetLedCountCommand,
            [PortCount, 0, 0, 0, 0, 0, 0]);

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

        var payload = new byte[1 + (PortCount * 2)];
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

        return RazerFeatureReport.CreateRequest(
            transactionId,
            (byte)payload.Length,
            RazerLegacyChromaProtocol.CommandClass,
            SetLedCountCommand,
            payload);
    }

    internal static int[] ReadLedCounts(byte[] response) => ReadLedCounts(response.AsSpan());

    internal static int[] ReadLedCounts(ReadOnlySpan<byte> response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length != 1 + (PortCount * 2) || data[0] != PortCount)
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
