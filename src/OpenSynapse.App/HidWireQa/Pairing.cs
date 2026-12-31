#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Radio = OpenSynapse.Windows.Protocols.RazerPairingProtocol;

namespace OpenSynapse.App;

internal static partial class HidWireQa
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
        var receiver = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00B3)!;
        var transport = new ReceiverStatusQaTransport();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        List<RazerHidDeviceConnection> ReadChildren(string key, byte[]? reply)
        {
            transport.Reply = reply;
            var children = new List<RazerHidDeviceConnection>();
            service.AddLinkedConnectionsAsync(children, receiver, $"HID#VID_1532&PID_00B3#{key}", [], key, default)
                .GetAwaiter().GetResult();
            return children;
        }
        var asleep = Frame("0400BF010000B8", 6, 2);
        var child = ReadChildren("a", asleep).Single();
        var other = ReadChildren("b", asleep).Single();
        Check(child.InstanceId == "a#linked-00B8" && other.InstanceId == "b#linked-00B8", "same-model receiver children");
        var parent = new RazerHidDeviceConnection(receiver, null, "a", RazerHidEndpointState.RecognizedButUnresolved,
            RazerHidDeviceService.GetCapabilities(receiver), RazerHidDeviceService.GetLightingZoneCapabilities(receiver), null);
        transport.Reply = Frame("0400BF010100B8", 6, 2);
        Check(!service.HasReconnectedLinkedDeviceAsync([parent, other]).GetAwaiter().GetResult() &&
            service.HasReconnectedLinkedDeviceAsync([parent, child]).GetAwaiter().GetResult(),
            "unresolved receiver checks only its own child's linker");
        Check(ReadChildren("a", null).Single().IsPlaceholder && ReadChildren("a", Frame("0100BF00", 6, 1)).Single().IsPlaceholder,
            "missing or busy status retains pairing");
        Check(ReadChildren("a", Frame("0100BF00", 6, 2)).Count == 0 && ReadChildren("a", null).Count == 0 &&
            ReadChildren("b", null).Single().IsPlaceholder, "confirmed empty status clears only that receiver");

        const string prefix = "razer_chroma_misc_set_hyperpolling_wireless_dongle_";
        receiver = receiver.WithCapabilitiesAndTransactions(receiver.SourceCapabilities, new Dictionary<string, byte>
        {
            [prefix + "pair_step1"] = 3, [prefix + "pair_step2"] = 4, [prefix + "unpair"] = 5,
        });
        var (start, finish) = RazerHidDeviceService.HyperPollingPair(receiver, 0x00B8);
        Check(start.Report.SequenceEqual(Frame("01004601", 3)) && finish.Report.SequenceEqual(Frame("0300410100B8", 4)) &&
            RazerHidDeviceService.HyperPollingUnpair(receiver, 0x00B8).Report.SequenceEqual(Frame("02004200B8", 5)),
            "HyperPolling uses distinct catalog transactions");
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

    private sealed class ReceiverStatusQaTransport : IRazerFeatureTransport
    {
        internal byte[]? Reply;

        public Task<byte[]> QueryPreparedForProductAsync(string devicePath, ushort logicalProductId, ReadOnlyMemory<byte> request,
            TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            logicalProductId == 0x00B3 && Radio.IsWirelessStatusRequest(request.Span)
                ? Task.FromResult(Reply ?? throw new TimeoutException())
                : throw new ArgumentException("Expected the receiver status GET.");

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) => throw new ArgumentException("Expected a product-specific GET.");
    }
}
#endif
