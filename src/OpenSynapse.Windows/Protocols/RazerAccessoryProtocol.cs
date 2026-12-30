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
        .Object("profile", "led", "transactionMask", "longReportId", "shortRequestLimit");
    private static readonly int Profile = Layout["profile"].Integer(1, ArgumentsOffset - 1),
        Led = Layout["led"].Integer(1, ArgumentsOffset - 1);
    internal static readonly byte TransactionMask = (byte)Layout["transactionMask"].Integer(1, 255),
        LongReportId = Layout["longReportId"].Byte();
    private static readonly PackJson Protocol25 = TrustedHidData.Load("razer-protocol25");
    private static readonly HidShortFeatureFrame Compact = new(Protocol25["frame"], ReportLength91);
    private static readonly HidShortFeatureFrame.Variant Standard = Compact.ParseVariant(Protocol25["variants"]["standard"]);
    private static readonly int ShortLimit = Layout["shortRequestLimit"].Integer(1, Standard.Length - ArgumentsOffset - 1);
    private static readonly (int, int)[] Echo = Protocol25["frame"]["echo"].Array(4, 4)
        .Select(x => x.Integer(0, ArgumentsOffset - 1)).Select(x => (x, x)).ToArray();
    private static readonly PackJson Status = Protocol25["status"];
    private static readonly int StatusOffset = Status["offset"].Integer(1, ArgumentsOffset - 1);
    private static readonly byte Success = Status["success"].Byte(), Unsupported = Status["unsupported"].Byte();
    private static readonly byte[] Retry = Status["readAgain"].Array(1, 256).Select(x => x.Byte()).ToArray();

    static RazerAccessoryProtocol()
    {
        if (Standard.Length != ReportLength65 || Profile == Led || (TransactionMask & (TransactionMask + 1)) != 0 ||
            Echo.Distinct().Count() != Echo.Length || !Echo.Contains((0, 0)) || !Echo.Contains((2, 2)) ||
            !Echo.Contains((RazerFeatureReport.CommandClassOffset, RazerFeatureReport.CommandClassOffset)) ||
            !Echo.Contains((RazerFeatureReport.CommandIdOffset, RazerFeatureReport.CommandIdOffset)))
            throw Layout.Error("invalid-accessory-envelope");
    }

    internal static byte ShortReportId => Standard.ReportId;

    internal static bool AcceptsReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response, bool validateStatus)
    {
        // Accessory firmware can change the declared payload length. Require report id, transaction and command only.
        if (response.Length != request.Length || response.Length < ArgumentsOffset ||
            HidReportExchange.MismatchedEcho(response, request, Echo) is not null) return false;
        if (!validateStatus || response[StatusOffset] == Success) return true;
        var status = response[StatusOffset];
        if (Retry.Contains(status)) return false;
        if (status == Unsupported) throw new NotSupportedException("The accessory does not support this command.");
        throw new InvalidOperationException($"Accessory command failed with status 0x{status:X2}.");
    }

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
