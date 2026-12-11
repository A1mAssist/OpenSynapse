using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    // Product main -> actual rzDevice25/Legacy/LegacyNoBrightness factory, then its
    // inherited _getTransactionId: 00..1E. Sources: razer-mw-full-cdn/bundles/<PID>/.
    // 0086/0088 retain OpenRazer's pinned compatibility banks; missing implementations
    // (00BE/BF, B005/B007, B00A/B00B) are deliberately outside this FF normalization.
    private static bool UsesMiddlewareMouseTransactions(ushort productId) =>
        RazerProductAliases.Canonical(productId) is
            0x0046 or 0x0050 or 0x0053 or 0x0059 or 0x005C or 0x0060 or
            0x0062 or 0x0063 or 0x0064 or 0x0065 or 0x0067 or 0x006A or
            0x006B or 0x006C or 0x006E or 0x0070 or 0x0071 or 0x0073 or
            0x0074 or 0x0075 or 0x0078 or 0x007A or 0x007C or 0x0080 or
            0x0083 or 0x0084 or 0x0085 or 0x008A or 0x008C or 0x008D or
            0x008F or 0x0091 or 0x0093 or 0x0094 or 0x0096 or 0x0098 or
            0x0099 or 0x009A or 0x009C or 0x009E or 0x00A1 or 0x00A3 or
            0x00A5 or 0x00A7 or 0x00AA or 0x00AF or 0x00B2 or 0x00B4 or
            0x00B6 or 0x00B8 or 0x00B9 or 0x00C0 or 0x00C2 or 0x00C4 or
            0x00C7 or 0x00CB or 0x00CC or 0x00D0 or 0x00D3 or 0x00D6 or
            0x00DA or 0x00DD or 0x00DE or 0x00E0 or 0x00E2 or 0x00E5 or
            0x00E7 or 0x00EB or 0x00EF;

    // These mains opt into isDualLinkDevice and their factory selects
    // rzDevice25DualLinkMouse, whose sendCommand adds 80 to Scan/Pair only.
    private static bool UsesDualLinkMouseTransactions(ushort productId) =>
        RazerProductAliases.Canonical(productId) is
            0x007C or 0x008F or 0x0094 or 0x009A or 0x009C or 0x00A5 or
            0x00A7 or 0x00AA or 0x00AF or 0x00B4 or 0x00B6 or 0x00B8 or
            0x00B9 or 0x00C0 or 0x00C4 or 0x00CC or 0x00D3 or 0x00D6 or
            0x00DA or 0x00DE or 0x00E2 or 0x00E7 or 0x00EB;
}
