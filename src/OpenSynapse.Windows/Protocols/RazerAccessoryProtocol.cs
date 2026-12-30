using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Frame helpers for standalone accessories that use either the 65-byte protocol-25
/// feature report or the legacy 91-byte feature report.
/// </summary>
internal static class RazerAccessoryProtocol
{
    internal const int ReportLength65 = 65;
    internal const int ReportLength91 = RazerFeatureReport.Length;
    internal const int ArgumentsOffset = RazerFeatureReport.ArgumentsOffset;
    private static readonly PackJson Layout = RazerAccessoryWire.Data["accessory"]
        .Object("profile", "led", "transactionMask", "longReportId", "shortRequestLimit", "exchange");
    private static readonly int Profile = Layout["profile"].Integer(1, ArgumentsOffset - 1),
        Led = Layout["led"].Integer(1, ArgumentsOffset - 1);
    internal static readonly byte TransactionMask = (byte)Layout["transactionMask"].Integer(1, 255),
        LongReportId = Layout["longReportId"].Byte();
    private static readonly HidShortFeatureFrame Compact = RazerProtocol25FeatureProtocol.Frame;
    private static readonly HidShortFeatureFrame.Variant Standard = RazerProtocol25FeatureProtocol.Standard;
    private static readonly int ShortLimit = Layout["shortRequestLimit"].Integer(1, Standard.Length - ArgumentsOffset - 1);
    internal static readonly HidFeaturePlan Exchange = new(Layout["exchange"], Compact, RazerProtocol25FeatureProtocol.Status, new(
        "An accessory feature report must be 64, 65 or 91 bytes.", "Could not open the accessory feature channel.",
        "Accessory feature write failed.", "Accessory feature read failed.",
        "The accessory channel is still occupied by a pending HID call.",
        "The accessory did not return a matching feature report.",
        "The accessory does not support this command.", "Accessory command"));

    static RazerAccessoryProtocol()
    {
        if (Standard.Length != ReportLength65 || Profile == Led || (TransactionMask & (TransactionMask + 1)) != 0 ||
            Compact.PayloadOffset != ArgumentsOffset || !Compact.Echoes(RazerFeatureReport.Frame.TransactionOffset) ||
            !Compact.Echoes(RazerFeatureReport.CommandClassOffset) || !Compact.Echoes(RazerFeatureReport.CommandIdOffset))
            throw Layout.Error("invalid-accessory-envelope");
    }

    internal static byte ShortReportId => Standard.ReportId;

    internal static byte[] CreateRequest(
        int reportLength,
        byte reportId,
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments)
    {
        if (reportLength == ReportLength91)
        {
            var report = RazerFeatureReport.CreateRequest(
                transactionId, dataSize, commandClass, commandId, arguments);
            report[0] = reportId;
            return report;
        }

        if (reportLength != ReportLength65)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reportLength),
                reportLength,
                "Accessory reports are 65 or 91 bytes.");
        }
        if (dataSize > ShortLimit || arguments.Length > ShortLimit)
            throw new ArgumentOutOfRangeException(nameof(dataSize));

        // Some short commands carry bytes beyond the declared size. Compact the fixed buffer
        // exactly as the 65-byte transport does, including its checksum over the transaction.
        var source = RazerFeatureReport.CreateRequestWithDeclaredSize(transactionId, dataSize, commandClass, commandId, arguments);
        return Compact.Encode(Standard with { ReportId = reportId }, source);
    }

    internal static byte[] CreateProfileRequest(
        byte transactionId,
        byte profileId,
        byte ledId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments)
    {
        var report = RazerFeatureReport.CreateRequest(
            transactionId,
            dataSize,
            commandClass,
            commandId,
            arguments);
        report[Profile] = profileId;
        report[Led] = ledId;
        report[^2] = RazerFeatureReport.CalculateCrc(report);
        return report;
    }

    internal static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response)
    {
        if (response.Length is not (ReportLength65 or ReportLength91))
        {
            throw new InvalidDataException(
                $"Accessory reports are 65 or 91 bytes; got {response.Length}.");
        }

        var length = response[RazerFeatureReport.DataSizeOffset];
        var maximum = response.Length - ArgumentsOffset - 2;
        if (length > maximum)
        {
            throw new InvalidDataException(
                $"Accessory response declares {length} argument bytes; {maximum} maximum.");
        }

        return response.Slice(ArgumentsOffset, length);
    }

    internal static int ReadUInt16BigEndian(ReadOnlySpan<byte> source, int offset) =>
        (source[offset] << 8) | source[offset + 1];

    internal static void WriteUInt16BigEndian(Span<byte> destination, int offset, int value)
    {
        if (value is < 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        destination[offset] = (byte)(value >> 8);
        destination[offset + 1] = (byte)value;
    }

    internal static bool MatchesCommand(
        ReadOnlySpan<byte> response,
        byte commandClass,
        byte commandId) =>
        response.Length is (ReportLength65 or ReportLength91) &&
        response[RazerFeatureReport.CommandClassOffset] == commandClass &&
        response[RazerFeatureReport.CommandIdOffset] == commandId;

    internal static bool MatchesProfileCommand(
        ReadOnlySpan<byte> response,
        byte commandClass,
        byte commandId,
        byte profileId,
        byte ledId) =>
        MatchesCommand(response, commandClass, commandId) &&
        response[Profile] == profileId &&
        response[Led] == ledId;

    internal static byte Checksum(ReadOnlySpan<byte> report) =>
        (Standard.Checksum with { End = report.Length - 2 }).Calculate(report);
}
