using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;
using Failure = OpenSynapse.Windows.Protocols.HidFeaturePipeline.Failure;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static readonly PackJson Policy = TrustedHidData.Load("razer-feature-transport")
        .Object("transactions", "replies", "retry");

    private static readonly HidTransactionRules Routing = new(Policy["transactions"],
        Enum.GetValues<CatalogFact>().ToDictionary(fact => fact.ToString().ToLowerInvariant(), fact => (ulong)fact));

    private static readonly HidFeatureReplyRules Replies = new(Frame, Policy["replies"]);

    private static readonly HidFeatureRetryRules Retry = new(Frame, Routing, Policy["retry"]);

    internal static readonly HidFeaturePipeline Pipeline = new(Frame, Routing, Replies, Retry, CatalogInput,
        RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, Error);

    private static Exception Error(Failure failure, string detail) => failure switch
    {
        Failure.PendingRead => new RazerHidReadPendingException(),
        Failure.Timeout => new RazerDeviceTimeoutException(detail),
        Failure.Busy => new RazerDeviceTimeoutException(detail, retryableBusy: true),
        Failure.StaleBusy => new RazerDeviceTimeoutException(detail, retryableBusy: true, requiresSessionReopen: true),
        Failure.Rejected => new RazerCommandRejectedException(detail),
        Failure.Unsupported => new RazerCommandUnsupportedException(detail),
        Failure.Mismatch => new RazerReportMismatchException(detail),
        Failure.Contended => new RazerEndpointContentionException(
            $"{RazerEndpointContentionException.LightingConflict} Stop competing lighting or Chroma output, then retry. " +
            $"Last foreign reply: {detail}."),
        _ => throw new ArgumentOutOfRangeException(nameof(failure)),
    };
}
