#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyIndexedDpi()
    {
        var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00A6)!;
        var state = new RazerHidDpiStages(2, [new(1, 400, 450, 0xABCD), new(2, 800, 1000, 0x1234)]);
        var bytes = RazerHidMouseProtocol.SetDpiStages(device, state, 1).Report;
        Check(Convert.ToHexString(bytes, 6, 20) == "11040601020200019001C2ABCD01032003E81234", "indexed XY stage write");
        var viper = ViperProduct184Protocol.CreateSetDpiStagesRequest(new(2, [new(1, 400, 450), new(2, 800, 1000)]));
        Check(Convert.ToHexString(viper, 6, 20) == "11040601020200019001C2000001032003E80000", "Viper stage write");
        Check(Convert.ToHexString(viper, 9, 17) == "01020200019001C2000001032003E80000",
            "Viper ignores read-only metadata when writing");
        bytes[1] = 2;
        bytes[8] = 0x86;
        foreach (byte first in new byte[] { 0, 1 })
        {
            bytes[12] = first;
            bytes[19] = (byte)(first + 1);
            bytes[6] = 38;
            bytes[89] = RazerFeatureReport.CalculateCrc(bytes);
            var read = RazerHidMouseProtocol.ParseDpiStages(device, bytes);
            Check(read.ActiveStage == 2 && read.Stages.SequenceEqual(state.Stages), "both numbering bases and Z metadata");
            Check(ViperDpiStagesProtocol.Parse(bytes).Stages[1] == new ViperDpiStage(2, 800, 1000), "Viper 38 byte reply");
        }
        foreach (var (offset, value) in new (int, byte)[] { (6, 16), (10, 3), (11, 6), (12, 2), (19, 3), (13, 0) })
        {
            var invalid = bytes.ToArray();
            invalid[offset] = value;
            if (offset == 13) invalid[14] = 1;
            invalid[89] = RazerFeatureReport.CalculateCrc(invalid);
            try { RazerHidMouseProtocol.ParseDpiStages(device, invalid); }
            catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException($"Invalid DPI stage byte accepted at {offset}");
        }
    }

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
        VerifyFeaturePayload();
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

    private static void VerifyFeaturePayload()
    {
        var frame = RazerFeatureReport.CreateRequestWithDeclaredSize(0x1F, 1, 0, 0x85, [0, 4]);
        frame[1] = 1;
        Check(RazerHidStandardProtocol.Arguments(frame, 1).SequenceEqual(new byte[] { 0 }) &&
            RazerHidStandardProtocol.RawArguments(frame) is { Length: 80 } raw && raw[1] == 4,
            "declared and full-capacity payload views");
        frame[1] = 2;
        frame[89] ^= 0x1F;
        Check(RazerHidStandardProtocol.Arguments(frame, 1).Length == 1, "transaction-inclusive payload XOR");
        Reject(frame[..^1], 1);
        Reject(frame, 2);
        foreach (var (offset, value) in new (int, byte)[] { (1, 3), (6, 81), (89, 0) })
        {
            var invalid = frame.ToArray();
            invalid[offset] = value;
            if (offset == 6) invalid[89] = RazerFeatureReport.CalculateCrc(invalid);
            Reject(invalid, 1);
        }

        static void Reject(byte[] invalid, byte minimum)
        {
            try { RazerHidStandardProtocol.Arguments(invalid, minimum); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid feature payload accepted");
        }
    }

    private static void VerifyScalarDpi()
    {
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var byteDevice = catalog.Find(0x1532, 0x0015)!;
        var frame = RazerHidMouseProtocol.SetDpi(byteDevice, 1600, 800).Report;
        Check(Convert.ToHexString(frame, 6, 6) == "0304013C1E00", "legacy-byte DPI write scale");
        var modern = catalog.Find(0x1532, 0x0025)!;
        frame = RazerHidMouseProtocol.SetDpi(modern, 1600, 800, 1).Report;
        Check(Convert.ToHexString(frame, 6, 10) == "07040501064003200000", "u16 DPI write offsets and storage");

        var response = RazerFeatureReport.CreateRequest(0x1F, 5, 4, 0x85, [0, 6, 64, 3, 32]);
        response[1] = 2;
        Check(RazerHidMouseProtocol.ParseDpi(response, false) == (1600, 800), "u16 DPI response layout");
        response = RazerFeatureReport.CreateRequest(0x1F, 2, 4, 0x81, [60, 120]);
        response[1] = 2;
        Check(RazerHidMouseProtocol.ParseDpi(response, true) == (1588, 3176), "byte DPI response scale");
        response = RazerFeatureReport.CreateRequest(0x1F, 2, 4, 0x81, [4, 44]);
        response[1] = 2;
        Check(RazerHidStandardProtocol.ParseP1Dpi(response) == (200, 1200), "P1 DPI scale");
    }
}
#endif
