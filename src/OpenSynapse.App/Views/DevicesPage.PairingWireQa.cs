#if DEBUG
using OpenSynapse.Windows.Protocols;
using Radio = OpenSynapse.Windows.Protocols.RazerPairingProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyPairingWireData()
    {
        const byte tx = 0x1D;
        var scan = Radio.CreateSetDeviceScanRequest(Radio.PairingTransactionId, Radio.ScanStart);
        var links = Radio.CreateGetMultipleDeviceWirelessConnectionStatusV2Request(tx);
        var active = Radio.CreateGetActiveWirelessConnectionStateRequest(tx);
        var pair = Radio.CreateSetDevicePairingModeRequest(tx, Radio.PairModeDefault, 0xABCD);
        Check(scan.SequenceEqual(Frame("01004601", 0)), "start scan");
        Check(Radio.CreateSetDeviceScanRequest(tx, Radio.ScanCancel).SequenceEqual(Frame("01004604")), "cancel scan");
        Check(pair.SequenceEqual(Frame("03004101ABCD")), "pair big-endian product");
        Check(Radio.CreateSetDeviceUnpairRequest(tx, 0xABCD).SequenceEqual(Frame("020042ABCD")), "unpair");
        Check(links.SequenceEqual(Frame("5000BF")) && Radio.IsWirelessStatusRequest(links), "receiver status");
        Check(active.SequenceEqual(Frame("0200C7")) && !Radio.IsWirelessStatusRequest(active), "active read");
        Check(Radio.CreateSetActiveWirelessConnectionStateRequest(tx, 5, 1).SequenceEqual(Frame("0200470501")), "active write");
        Check(Radio.ParsePairingMode(Frame("01004104", 5, 1), pair) == 4, "rotated transaction ID");
        Check(Radio.ParseActiveWirelessConnectionState(Frame("0200C70501", 7, 2), active) == new RazerWirelessConnectionState(5, 1), "active reply");
        var result = Radio.ParseMultipleDeviceWirelessConnectionStatusV2(Frame("0700BF0201ABCD000123", 6, 2), links);
        Check(result.Count == 2 && result[0] == new RazerWirelessDeviceConnectionStatus(Radio.WirelessLinkConnected, 0xABCD) &&
              result[1] == new RazerWirelessDeviceConnectionStatus(0, 0x0123), "receiver entries");
        Check(Radio.ParseMultipleDeviceWirelessConnectionStatusV2(Frame("0100BF00", 6, 2), links).Count == 0, "empty receiver");
        var damaged = Frame("0100BF00", 6, 2);
        damaged[89] ^= 0x01;
        foreach (var invalid in new[] { damaged, Frame("0100BF00", 6, 3), Frame("0400BF0201ABCD", 6, 2),
                     Frame("0100C700", 6, 2), Frame("5100BF00", 6, 2), Frame("0000BF", 6, 2) })
        {
            try { Radio.ParseMultipleDeviceWirelessConnectionStatusV2(invalid, links); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Pairing QA accepted a malformed receiver status.");
        }

        static byte[] Frame(string data, byte transaction = tx, byte status = 0)
        {
            var report = new byte[91];
            report[1] = status;
            report[2] = transaction;
            Convert.FromHexString(data).CopyTo(report, 6);
            foreach (var value in report.AsSpan(3, 86)) report[89] ^= value;
            return report;
        }

        static void Check(bool valid, string label)
        {
            if (!valid) throw new InvalidOperationException($"Pairing wire QA failed: {label}.");
        }
    }
}
#endif
