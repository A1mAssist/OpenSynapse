using OpenSynapse.Core.DevicePacks;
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
}
