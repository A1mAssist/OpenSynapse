#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyArgbWireData()
    {
        RazerHidColor[] twoColors = [new(0x10, 0x20, 0x30), new(0x41, 0x52, 0x63)];
        for (byte channel = 0; channel < 6; channel++)
        {
            var expected = new byte[320];
            byte[] prefix = [channel == 5 ? (byte)0x84 : (byte)0x04, channel, channel,
                0, 1, 0x10, 0x20, 0x30, 0x41, 0x52, 0x63];
            prefix.CopyTo(expected, 0);
            Check(RazerHidArgbFrame.Create(channel, twoColors).SequenceEqual(expected), $"wired ARGB row {channel}");
        }

        for (var port = 0; port < 3; port++)
        {
            var expected = new byte[381];
            byte[] prefix = [(byte)(26 + port), port == 2 ? (byte)0x84 : (byte)0x04, (byte)port, (byte)port,
                0, 1, 0x10, 0x20, 0x30, 0x41, 0x52, 0x63];
            prefix.CopyTo(expected, 0);
            Check(RazerWirelessArgbProtocol.Create(port, twoColors).SequenceEqual(expected), $"wireless ARGB row {port}");
        }

        var wiredMax = new RazerHidColor[80];
        wiredMax[^1] = twoColors[1];
        var wiredExpected = new byte[320];
        Convert.FromHexString("840505004F").CopyTo(wiredExpected, 0);
        Convert.FromHexString("415263").CopyTo(wiredExpected, 242);
        Check(RazerHidArgbFrame.Create(5, wiredMax).SequenceEqual(wiredExpected), "wired ARGB 80 LEDs");

        var wirelessMax = new RazerHidColor[120];
        wirelessMax[^1] = twoColors[1];
        var wirelessExpected = new byte[381];
        Convert.FromHexString("1C8402020077").CopyTo(wirelessExpected, 0);
        Convert.FromHexString("415263").CopyTo(wirelessExpected, 363);
        Check(RazerWirelessArgbProtocol.Create(2, wirelessMax).SequenceEqual(wirelessExpected), "wireless ARGB 120 LEDs");

        Reject<ArgumentOutOfRangeException>(() => RazerHidArgbFrame.Create(6, twoColors), "wired ARGB invalid channel");
        Reject<ArgumentOutOfRangeException>(() => RazerHidArgbFrame.Create(0, []), "wired ARGB empty row");
        Reject<ArgumentOutOfRangeException>(() => RazerHidArgbFrame.Create(0, new RazerHidColor[81]), "wired ARGB 81 LEDs");
        Reject<ArgumentOutOfRangeException>(() => RazerWirelessArgbProtocol.Create(-1, twoColors), "wireless ARGB negative port");
        Reject<ArgumentOutOfRangeException>(() => RazerWirelessArgbProtocol.Create(3, twoColors), "wireless ARGB invalid port");
        Reject<ArgumentOutOfRangeException>(() => RazerWirelessArgbProtocol.Create(0, []), "wireless ARGB empty row");
        Reject<ArgumentOutOfRangeException>(() => RazerWirelessArgbProtocol.Create(0, new RazerHidColor[121]), "wireless ARGB 121 LEDs");

        VerifyFeature(RazerLegacyChromaProtocol.SetCustomFrameMode(0x3F), "00003F0000000C0F02000008", 0x09, "ARGB custom-frame mode");
        Check(RazerWirelessArgbProtocol.CustomFrameEffectId == 8, "ARGB mode readback effect ID");
        var read = RazerWirelessArgbProtocol.CreateGetLedCounts(0x20);
        var write = RazerWirelessArgbProtocol.CreateSetLedCounts(0x21, [1, 0, 120]);
        VerifyFeature(read, "000020000000070F8803000000000000", 0x83, "wireless ARGB get counts");
        VerifyFeature(write, "000021000000070F08031A011B001C78", 0x67, "wireless ARGB set counts");
        var response = (byte[])write.Clone();
        response[1] = 2;
        response[8] = 0x88;
        response[89] = 0xE7;
        Check(RazerWirelessArgbProtocol.ReadLedCounts(response).SequenceEqual(new[] { 1, 0, 120 }), "wireless ARGB read counts");
        Reject<ArgumentException>(() => RazerWirelessArgbProtocol.CreateSetLedCounts(0x21, [1, 2]), "wireless ARGB missing port count");
        Reject<ArgumentOutOfRangeException>(() => RazerWirelessArgbProtocol.CreateSetLedCounts(0x21, [1, 0, 121]), "wireless ARGB count exceeds limit");
        Reject<InvalidDataException>(() => RazerWirelessArgbProtocol.ReadLedCounts(response.AsSpan(0, 90)), "wireless ARGB truncated report");
        foreach (var (offset, value) in new (int, byte)[] { (6, 6), (6, 8), (9, 2), (10, 27), (15, 121) })
        {
            var invalid = (byte[])response.Clone();
            invalid[offset] = value;
            Reject<InvalidDataException>(() => RazerWirelessArgbProtocol.ReadLedCounts(invalid), $"wireless ARGB invalid field {offset}={value}");
        }

        static void VerifyFeature(byte[] report, string prefix, byte crc, string name)
        {
            var expected = new byte[91];
            Convert.FromHexString(prefix).CopyTo(expected, 0);
            expected[89] = crc;
            Check(report.SequenceEqual(expected), name);
        }

        static void Reject<TException>(Action action, string name) where TException : Exception
        {
            try { action(); }
            catch (TException) { return; }
            Check(false, name);
        }
    }
}
#endif
