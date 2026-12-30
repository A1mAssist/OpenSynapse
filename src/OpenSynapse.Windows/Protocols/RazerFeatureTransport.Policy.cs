using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;
using Failure = OpenSynapse.Windows.Protocols.HidFeaturePipeline.Failure;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static readonly PackJson Policy = TrustedHidData.Load("razer-feature-transport")
        .Object("initialTransaction", "readScanClasses", "transactions", "replies", "retry");

    internal static readonly byte InitialTransaction = Policy["initialTransaction"].Byte();
    private static readonly byte[] ReadScanClasses = Policy["readScanClasses"].Array(1, 32).Select(c => c.Byte()).ToArray();

    // The host fixes the read bit. A catalog must never be able to sweep the write half.
    internal static IEnumerable<byte[]> ReadScanRequests()
    {
        foreach (var cls in ReadScanClasses)
            for (var id = 0x80; id <= byte.MaxValue; id++)
                yield return Frame.Encode(InitialTransaction, new(0, cls, (byte)id), []);
    }

    internal static readonly HidTransactionRules Routing = new(Policy["transactions"],
        Enum.GetValues<CatalogFact>().ToDictionary(fact => fact.ToString().ToLowerInvariant(), fact => (ulong)fact));

    internal static readonly HidFeatureReplyRules Replies = new(Frame, Policy["replies"]);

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
