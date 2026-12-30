using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public static class RazerFeatureReport
{
    public const int Length = 91;
    public const int ArgumentsOffset = 9;
    public const int DataSizeOffset = 6;
    public const int CommandClassOffset = 7;
    public const int CommandIdOffset = 8;
    internal const int RazerHidLogicalLength = Length - 1;
    private static readonly HidFeatureFrame Frame = new(
        TrustedHidData.Load("razer-feature"), Length, ArgumentsOffset, DataSizeOffset);

    internal static byte[] CreateRequest(byte transactionId, HidFeatureCommand command, ReadOnlySpan<byte> arguments = default) =>
        CreateRequest(transactionId, command.Size, command.Class, command.Id, arguments);

    public static byte[] CreateRequest(
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments)
        => CreateRequestCore(
            transactionId,
            dataSize,
            commandClass,
            commandId,
            arguments,
            allowArgumentsBeyondDeclaredSize: false);

    internal static byte[] CreateRequestWithDeclaredSize(
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments)
        => CreateRequestCore(
            transactionId,
            dataSize,
            commandClass,
            commandId,
            arguments,
            allowArgumentsBeyondDeclaredSize: true);

    internal static byte[] CreateRequestFromRazerHidLogical(
        ReadOnlySpan<byte> logicalReport,
        byte reportId = 0)
    {
        if (logicalReport.Length != RazerHidLogicalLength)
        {
            throw new ArgumentException(
                $"RazerHid logical reports must be {RazerHidLogicalLength} bytes.",
                nameof(logicalReport));
        }
        // Linux report/response indexes select its USB transport path; they are not report bytes.
        var windowsReport = new byte[Length];
        windowsReport[0] = reportId;
        logicalReport.CopyTo(windowsReport.AsSpan(1));
        if (!Frame.ValidPreparedRequest(windowsReport))
            throw new ArgumentException("RazerHid logical request header or CRC is invalid.", nameof(logicalReport));
        return windowsReport;
    }

    internal static void ValidatePreparedStarlightRequest(ReadOnlySpan<byte> report)
    {
        ValidatePreparedRequest(report);
        if (report[1] != 0x00 ||
            report[2] != 0xFF ||
            report[3] != 0x00 ||
            report[4] != 0x00 ||
            report[5] != 0x00 ||
            report[6] != 0x09 ||
            report[7] != 0x03 ||
            report[8] != 0x0A ||
            report[ArgumentsOffset] != 0x19 ||
            report[ArgumentsOffset + 1] is < 0x01 or > 0x03 ||
            report[ArgumentsOffset + 2] is < 0x01 or > 0x03 ||
            report[18..89].ContainsAnyExcept((byte)0x00) ||
            report[90] != 0x00 ||
            report[89] != CalculateCrc(report))
        {
            throw new ArgumentException("The prebuilt Starlight report is invalid.", nameof(report));
        }

        var colorMode = report[ArgumentsOffset + 1];
        var colors = report[(ArgumentsOffset + 3)..(ArgumentsOffset + 9)];
        if ((colorMode == 0x03 && colors.ContainsAnyExcept((byte)0x00)) ||
            (colorMode == 0x01 && colors[3..].ContainsAnyExcept((byte)0x00)))
        {
            throw new ArgumentException("The prebuilt Starlight report has an invalid color mode.", nameof(report));
        }
    }

    internal static void ValidatePreparedRequest(ReadOnlySpan<byte> report)
    {
        // Byte 0 is the HID report id and belongs to the prepared request: protocol 25
        // devices use 0, the gamepad family uses 4.
        if (!Frame.ValidPreparedRequest(report))
        {
            throw new ArgumentException("Prepared Razer feature request is invalid.", nameof(report));
        }
    }

    private static byte[] CreateRequestCore(
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments,
        bool allowArgumentsBeyondDeclaredSize)
    {
        try
        {
            return Frame.Encode([transactionId, dataSize, commandClass, commandId], dataSize,
                arguments, allowArgumentsBeyondDeclaredSize);
        }
        catch (ArgumentOutOfRangeException) { throw new ArgumentOutOfRangeException(nameof(dataSize)); }
    }

    public static byte CalculateCrc(ReadOnlySpan<byte> report)
    {
        if (report.Length != Length)
        {
            throw new ArgumentException($"Razer feature reports must be {Length} bytes.", nameof(report));
        }

        return Frame.Checksum(report);
    }

    public static bool Matches(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch = false) =>
        MatchesTransaction(request, response, allowRemainingPacketsMismatch) && Frame.ValidChecksum(response);

    /// <summary>
    /// Validates a reply for a parser that only holds a rebuilt request. The transport
    /// rotates the transaction id before every query, so a parser that rebuilds the
    /// request from the manifest compares a stale transaction id and rejects a reply the
    /// device already accepted. The transport matched the transaction, command and
    /// checksum on the report it actually sent, so a parser only has to agree on the
    /// command it asked for.
    /// </summary>
    internal static bool MatchesCommand(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch = false) =>
        Frame.MatchesEcho(request, response, allowRemainingPacketsMismatch) && IsAcceptedChecksum(response);

    /// <summary>
    /// Some firmware folds the transaction id into the response checksum. The Leviathan
    /// V2 X does, so a report that carries its transaction id in the checksum fails the
    /// shared range by exactly that id.
    /// </summary>
    public static bool MatchesWithTransactionChecksum(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch = false) =>
        MatchesTransaction(request, response, allowRemainingPacketsMismatch) &&
        Frame.ValidChecksum(response, withTransaction: true);

    /// <summary>
    /// Matches the 054A route the same way the 1354 middleware does: transaction, command
    /// class and command id identify the exchange. Firmware revisions disagree about the
    /// checksum range, and the middleware never validates the reply checksum, so a checksum
    /// difference alone must not turn a readable soundbar into a communication failure.
    /// </summary>
    public static bool MatchesLeviathanResponse(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch = false) =>
        MatchesTransaction(request, response, allowRemainingPacketsMismatch);

    /// <summary>
    /// The 00A4 linker answers with the same checksum for every transaction; the dock
    /// firmware does not produce the checksum this shared range expects. The official
    /// middleware matches the transaction, class and command, and ignores the checksum.
    /// Linked firmware answers several commands with a shorter payload than the request
    /// buffer (profile ids: 2 bytes for an 80-byte request), so only reject replies that
    /// exceed the requested size.
    /// </summary>
    internal static bool MatchesMouseDockLinkerResponse(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch = false) =>
        MatchesTransaction(request, response, allowRemainingPacketsMismatch) && response[6] <= request[6];

    internal static bool MatchesTransaction(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response,
        bool allowRemainingPacketsMismatch) =>
        Frame.MatchesEcho(request, response, allowRemainingPacketsMismatch) &&
        (response[2] == request[2] || request[2] == 0xFF);

    /// <summary>
    /// True when the report carries either checksum range. The transport already dropped
    /// a response that failed the range its own firmware uses, so the parse gate only has
    /// to agree with the form that reached it.
    /// </summary>
    internal static bool IsAcceptedChecksum(ReadOnlySpan<byte> report) =>
        Frame.ValidChecksum(report) || Frame.ValidChecksum(report, withTransaction: true);

    internal static bool MatchesReportId(ReadOnlySpan<byte> response, byte reportId) =>
        response.Length == Length && response[0] == reportId;

    internal static bool IsSuccessfulResponse(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        byte minimumArguments,
        bool allowRemainingPacketsMismatch = false) =>
        Frame.MatchesEcho(request, response, ignoreRemaining: true) &&
        Frame.AcceptsStatus(response) &&
        // The transport already matched the transaction, command and checksum, so a
        // firmware that answers with more payload than the request declared is still
        // this command's reply. Callers that read only part of it opt into that here;
        // the rest keep demanding the exact length they asked for.
        (allowRemainingPacketsMismatch
            ? response[6] >= minimumArguments
            : response[6] == request[6]) &&
        minimumArguments <= response[6] &&
        IsAcceptedChecksum(response);

    internal static bool IsAcceptedStatus(byte status) => Frame.AcceptsStatus(status);

    internal static ReadOnlySpan<byte> ReadPayload(ReadOnlySpan<byte> response, byte minimumLength, bool fullCapacity = false) =>
        Frame.ReadPayload(response, minimumLength, fullCapacity);
}
