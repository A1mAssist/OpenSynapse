#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyFeatureFrames()
    {
        var request = RazerFeatureReport.CreateRequest(0x1F, 2, 7, 0x80, [1, 0xFE]);
        var expected = new byte[91];
        Convert.FromHexString("00001F00000002078001FE").CopyTo(expected, 0);
        expected[89] = 0x7A;
        Check(request.SequenceEqual(expected), "feature header, zero padding and XOR");
        expected[0] = 4;
        Check(RazerFeatureReport.CreateRequestFromRazerHidLogical(request.AsSpan(1), 4).SequenceEqual(expected),
            "logical HID request with gamepad report id");
        RazerFeatureReport.ValidatePreparedRequest(expected);
        expected[0] = 0;
        expected[1] = 2;
        Check(RazerFeatureReport.Matches(request, expected) && !RazerFeatureReport.Matches(request, expected.AsSpan(1)),
            "strict feature response length");
        expected[89] ^= 0x1F;
        Check(!RazerFeatureReport.Matches(request, expected) && RazerFeatureReport.MatchesWithTransactionChecksum(request, expected)
            && RazerFeatureReport.MatchesCommand(request, expected), "transaction XOR is route-specific");
        expected[89] = 0;
        Check(RazerFeatureReport.MatchesLeviathanResponse(request, expected) && !RazerFeatureReport.MatchesCommand(request, expected),
            "soundbar exception does not relax other routes");
        expected[6] = 3;
        Check(!RazerFeatureReport.MatchesMouseDockLinkerResponse(request, expected), "linker oversized response");
        expected[6] = 1;
        Check(RazerFeatureReport.MatchesMouseDockLinkerResponse(request, expected), "linker shortened response");
        expected[6] = 2;
        expected[89] = 0x7A;
        foreach (var i in new[] { 2, 3, 4, 7, 8 })
        {
            expected[i] ^= 1;
            if (i != 2) expected[89] ^= 1;
            Check(!RazerFeatureReport.Matches(request, expected) &&
                RazerFeatureReport.Matches(request, expected, true) == (i is 3 or 4) &&
                RazerFeatureReport.MatchesCommand(request, expected) == (i == 2), $"feature echo {i}");
            expected[i] ^= 1;
            if (i != 2) expected[89] ^= 1;
        }
        request[2] = 0xFF;
        Check(RazerFeatureReport.Matches(request, expected), "wildcard transaction");
        var full = new byte[80];
        full[^1] = 0x55;
        Check(RazerFeatureReport.CreateRequestWithDeclaredSize(0, 1, 0, 0, full)[89] == 0x54,
            "checksum includes last byte beyond declared size");
        try { RazerFeatureReport.CreateRequest(0, 1, 0, 0, full); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Unexpected overlong standard request");
    }
}
#endif
