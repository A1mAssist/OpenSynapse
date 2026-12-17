using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Glitter-family mice stream raw RGB rows to USB interface 1 as one feature
/// report. The frame payload is 320 bytes wired (321 with the report byte) and
/// 380 bytes wireless (381 with the report byte). Their 91-byte 0F:03 row path
/// belongs to a different lighting engine and leaves these models dark.
/// </summary>
internal static class RazerGlitterLightingProtocol
{
    private const int WiredReportLength = 321;
    private const int WirelessReportLength = 381;
    private const byte MoreRows = 0x04;
    private const byte LastRow = 0x84;

    internal static bool IsGlitterDevice(ushort productId) => productId is
        0x00AA or 0x00AB or 0x00CC or 0x00CD or 0x00D6 or 0x00D7;

    /// <summary>
    /// Glitter-family firmware does not provide a working hardware brightness
    /// control. Their official implementations dim the RGB bytes before sending
    /// each frame, so brightness belongs in the colour data, not 0F:04.
    /// </summary>
    internal static bool UsesSoftwareBrightness(ushort productId) =>
        IsGlitterDevice(productId);

    private static bool UsesWirelessReportLength(ushort productId) => productId is
        0x00AB or 0x00CD or 0x00D7;

    internal static int ReportLength(ushort productId) =>
        IsGlitterDevice(productId)
            ? (UsesWirelessReportLength(productId) ? WirelessReportLength : WiredReportLength)
            : throw new NotSupportedException(
                $"RazerHid device 1532:{productId:X4} does not use Glitter feature frames.");

    internal static byte[] CreateRow(
        RazerHidDeviceDefinition device,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(colors);
        if (!IsGlitterDevice(device.ProductId))
        {
            throw new NotSupportedException(
                $"RazerHid device 1532:{device.ProductId:X4} does not use Glitter feature frames.");
        }
        if (colors.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(colors));
        }

        var matrix = device.MatrixDimensions ??
            throw new NotSupportedException("The Glitter device does not expose matrix dimensions.");
        var stopColumn = startColumn + colors.Count - 1;
        if (row >= matrix.Rows || startColumn + colors.Count > matrix.Columns ||
            stopColumn > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(colors),
                "Custom row exceeds the declared device matrix.");
        }

        var report = new byte[ReportLength(device.ProductId)];
        report[0] = 0x00;
        report[1] = row == matrix.Rows - 1 ? LastRow : MoreRows;
        report[2] = row;
        report[3] = row;
        report[4] = startColumn;
        report[5] = checked((byte)stopColumn);
        var offset = 6;
        foreach (var color in colors)
        {
            if (offset + 2 >= report.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(colors));
            }
            report[offset++] = color.Red;
            report[offset++] = color.Green;
            report[offset++] = color.Blue;
        }
        return report;
    }
}
