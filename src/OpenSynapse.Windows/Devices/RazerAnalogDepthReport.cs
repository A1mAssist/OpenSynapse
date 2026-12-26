namespace OpenSynapse.Windows.Devices;

public readonly record struct RazerAnalogDepthSample(byte KeyId, ushort Depth);

/// <summary>
/// Parses the 0266 (0x07) and 02D1 (0x0B) depth snapshots.
/// The 02D1 report has one count byte
/// followed by up to fifteen big-endian fwID/depth records; the remaining
/// bytes are zero padding. This layout comes from the Huntsman V3 analog
/// protocol documentation and is kept strict so a truncated or misaligned
/// report releases host outputs instead of inventing key events.
/// </summary>
public static class RazerAnalogDepthReport
{
    public const byte ReportId = 0x0B;
    public const byte AnalogV1ReportId = 0x07;
    public const int MaximumEntries = 15;
    public const int ReportLength = 47;
    private const int HeaderLength = 2;
    private const int EntryLength = 3;

    public static IReadOnlyList<RazerAnalogDepthSample> Parse(ReadOnlySpan<byte> report)
    {
        if (report.Length != ReportLength)
        {
            throw new InvalidDataException(
                $"Analog depth report 0x0B must be {ReportLength} bytes, got {report.Length}.");
        }
        if (report[0] != ReportId)
        {
            throw new InvalidDataException(
                $"Expected analog depth report 0x{ReportId:X2}, got 0x{report[0]:X2}.");
        }
        var count = report[1];
        if (count > MaximumEntries)
        {
            throw new InvalidDataException(
                $"Analog depth report declares {count} entries; maximum is {MaximumEntries}.");
        }

        var samples = new List<RazerAnalogDepthSample>(count);
        var seen = new HashSet<byte>();
        for (var index = 0; index < count; index++)
        {
            var offset = HeaderLength + index * EntryLength;
            var keyId = report[offset];
            if (!RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(0x02D1) ||
                !RazerHuntsmanV3ProKeys.TryGetHidUsage(keyId, out _))
            {
                throw new InvalidDataException(
                    $"Analog depth report contains unknown firmware key 0x{keyId:X2}.");
            }
            if (!seen.Add(keyId))
            {
                throw new InvalidDataException(
                    $"Analog depth report contains firmware key 0x{keyId:X2} more than once.");
            }
            var depth = (ushort)((report[offset + 1] << 8) | report[offset + 2]);
            samples.Add(new RazerAnalogDepthSample(keyId, depth));
        }

        for (var offset = HeaderLength + count * EntryLength; offset < report.Length; offset++)
        {
            if (report[offset] != 0)
            {
                throw new InvalidDataException("Analog depth report has non-zero padding.");
            }
        }
        return samples;
    }

    public static IReadOnlyList<RazerAnalogDepthSample> ParseOrZero(ReadOnlySpan<byte> report)
    {
        try
        {
            return Parse(report);
        }
        catch (InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>
    /// Parses the 0266 Huntsman V2 Analog driver-mode report 0x07: a report id
    /// followed by (fwID, depth) byte pairs and a zero fwID terminator. Keys not
    /// present in the report are up.
    /// </summary>
    public static IReadOnlyList<RazerAnalogDepthSample> ParseAnalogV1(ReadOnlySpan<byte> report)
    {
        if (report.Length < 2 || report[0] != AnalogV1ReportId)
        {
            throw new InvalidDataException(
                $"Expected an analog-v1 depth report 0x{AnalogV1ReportId:X2}.");
        }
        var samples = new List<RazerAnalogDepthSample>();
        Span<bool> seen = stackalloc bool[256];
        seen.Clear();
        for (var offset = 1; offset < report.Length; offset += 2)
        {
            var keyId = report[offset];
            if (keyId == 0)
            {
                return samples;
            }
            if (offset + 1 >= report.Length)
                throw new InvalidDataException("Analog-v1 depth report ends in a partial key sample.");
            if (!RazerHuntsmanV3ProKeys.TryGetHidUsage(keyId, out _))
            {
                throw new InvalidDataException(
                    $"Analog-v1 depth report contains unknown firmware key 0x{keyId:X2}.");
            }
            if (seen[keyId])
            {
                throw new InvalidDataException(
                    $"Analog-v1 depth report contains firmware key 0x{keyId:X2} more than once.");
            }
            seen[keyId] = true;
            samples.Add(new(keyId, report[offset + 1]));
        }
        throw new InvalidDataException("Analog-v1 depth report is missing its terminator.");
    }
}
