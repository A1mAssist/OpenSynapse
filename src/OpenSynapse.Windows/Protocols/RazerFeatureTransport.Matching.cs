using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    internal static RazerResponseMatch ClassifyResponse(
        ReadOnlySpan<byte> request,
        byte[] candidate,
        byte responseReportId,
        bool usesLeviathanReportId,
        bool allowRemainingPacketsMismatch,
        bool usesMouseDockLinker = false,
        bool usesMarciAudio = false)
    {
        if (request.Length != RazerFeatureReport.Length || candidate.Length != RazerFeatureReport.Length)
        {
            return RazerResponseMatch.Mismatched;
        }
        var matches = usesLeviathanReportId
            ? RazerFeatureReport.MatchesLeviathanResponse(request, candidate, allowRemainingPacketsMismatch)
            : usesMouseDockLinker
                ? RazerFeatureReport.MatchesMouseDockLinkerResponse(request, candidate, allowRemainingPacketsMismatch)
                : usesMarciAudio
                    ? RazerAudioFeatureProtocol.MatchesMarciResponse(request, candidate)
                    : RazerFeatureReport.Matches(request, candidate, allowRemainingPacketsMismatch);
        // The 1354 middleware never checks the reply's report id; the feature collection
        // only has one feature report and the transaction plus command identify it.
        if (!usesLeviathanReportId && !RazerFeatureReport.MatchesReportId(candidate, responseReportId))
        {
            matches = false;
        }
        if (matches)
        {
            if (usesMouseDockLinker)
            {
                // Downstream parsers still enforce a checksum. Normalize the dock reply
                // after the middleware's transaction/command gate accepted it.
                candidate[Frame.ChecksumOffset] = RazerFeatureReport.CalculateCrc(candidate);
            }
            return RazerResponseMatch.Matched;
        }
        if (candidate[Frame.StatusOffset] != Reply.Busy)
        {
            return RazerResponseMatch.Mismatched;
        }

        // A same-exchange BUSY that failed validation (CRC or report id) is corruption,
        // not a receipt left by an earlier command; keep its mismatch reason.
        var sameExchange = RazerFeatureReport.MatchesTransaction(request, candidate, allowRemainingPacketsMismatch);
        return sameExchange ? RazerResponseMatch.Mismatched : RazerResponseMatch.BusyReceipt;
    }
}
