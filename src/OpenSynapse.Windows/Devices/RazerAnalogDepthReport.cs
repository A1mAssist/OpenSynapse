using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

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
    private static readonly PackJson Depth = RazerAnalogWire.Definition["depth"].Object(
        "reportId", "length", "countOffset", "first", "stride", "key", "depthBE");
    public static byte ReportId { get; } = Depth["reportId"].Byte();
    public static int ReportLength { get; } = Depth["length"].Integer(5, 255);
    private static readonly int HeaderLength = Depth["first"].Integer(2, ReportLength - 3);
    private static readonly int CountOffset = Depth["countOffset"].Integer(1, HeaderLength - 1);
    private static readonly int EntryLength = Depth["stride"].Integer(3, ReportLength - HeaderLength);
    private static readonly int KeyOffset = Depth["key"].Integer(0, EntryLength - 3);
    private static readonly int DepthOffset = Depth["depthBE"].Integer(KeyOffset + 1, EntryLength - 2);
    public static int MaximumEntries => (ReportLength - HeaderLength) / EntryLength;

    private static readonly PackJson V1 = RazerAnalogWire.Definition["depthV1"].Object(
        "reportId", "first", "stride", "key", "depth", "endKey");
    public static byte AnalogV1ReportId { get; } = V1["reportId"].Byte();
    private static readonly int V1First = V1["first"].Integer(1, 64);
    private static readonly int V1Stride = V1["stride"].Integer(2, 64);
    private static readonly int V1Key = V1["key"].Integer(0, V1Stride - 2);
    private static readonly int V1Depth = V1["depth"].Integer(V1Key + 1, V1Stride - 1);
    private static readonly byte V1End = V1["endKey"].Byte();
    internal static int AnalogV1MinimumInputLength => V1First + V1Stride + V1Key + 1;

    public static IReadOnlyList<RazerAnalogDepthSample> Parse(ReadOnlySpan<byte> report)
    {
        if (report.Length != ReportLength)
        {
            throw new InvalidDataException(
                $"Analog depth report 0x{ReportId:X2} must be {ReportLength} bytes, got {report.Length}.");
        }
        if (report[0] != ReportId)
        {
            throw new InvalidDataException(
                $"Expected analog depth report 0x{ReportId:X2}, got 0x{report[0]:X2}.");
        }
        var count = report[CountOffset];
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
            var keyId = report[offset + KeyOffset];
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
            var depth = BinaryPrimitives.ReadUInt16BigEndian(report[(offset + DepthOffset)..]);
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
        if (report.Length <= V1First + V1Key || report[0] != AnalogV1ReportId)
        {
            throw new InvalidDataException(
                $"Expected an analog-v1 depth report 0x{AnalogV1ReportId:X2}.");
        }
        var samples = new List<RazerAnalogDepthSample>();
        Span<bool> seen = stackalloc bool[256];
        seen.Clear();
        for (var offset = V1First; offset + V1Key < report.Length; offset += V1Stride)
        {
            var keyId = report[offset + V1Key];
            if (keyId == V1End)
            {
                return samples;
            }
            if (offset + V1Depth >= report.Length)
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
            samples.Add(new(keyId, report[offset + V1Depth]));
        }
        throw new InvalidDataException("Analog-v1 depth report is missing its terminator.");
    }
}
