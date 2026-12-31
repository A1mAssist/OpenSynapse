using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static HidFeatureReplyRules.Profile ReplyProfile(string devicePath, ushort? logicalProductId, bool session)
    {
        DeviceIdParser.TryParse(devicePath, out var vendor, out var physical);
        return Replies.Select(vendor, physical, logicalProductId, session);
    }

    internal static RazerResponseMatch ClassifyResponse(
        ReadOnlySpan<byte> request, byte[] candidate, byte responseReportId, string devicePath,
        ushort? logicalProductId = null, bool allowRemainingPacketsMismatch = false, bool session = false) =>
        Replies.Classify(ReplyProfile(devicePath, logicalProductId, session), request, candidate,
            responseReportId, allowRemainingPacketsMismatch, canPoll: false) switch
        {
            HidFeatureReplyRules.Result.Mismatched => RazerResponseMatch.Mismatched,
            HidFeatureReplyRules.Result.StaleBusy => RazerResponseMatch.BusyReceipt,
            _ => RazerResponseMatch.Matched,
        };
}
