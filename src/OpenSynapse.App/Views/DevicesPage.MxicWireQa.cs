#if DEBUG
using System.Threading;
using System.Threading.Tasks;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Mxic = OpenSynapse.Windows.Protocols.RazerMxicHeadsetProtocol;
using Valkyrie = OpenSynapse.Windows.Protocols.RazerValkyrieHeadsetProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyMxicWireData()
    {
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException(name);
        }

        Check(Mxic.SupportsWirelessConnectionStatus(0x0584) && !Mxic.SupportsWirelessConnectionStatus(0x0583) &&
            Mxic.UsesMabelT1(0x053C) && !Mxic.SupportsAnc(0x0555) && Valkyrie.SupportsAnc.Contains(0x101F) &&
            Mxic.UsesJolietCommands(0x05AD) && RazerMxicWire.For(0x05AD).CombinedEqWrite && !RazerMxicWire.For(0x05AB).CombinedEqWrite,
            "MXIC physical channel exceptions");
        Check(RazerMxicHeadsetService.SupportsBattery(0x05B3) && !RazerMxicHeadsetService.SupportsBattery(0x057C) &&
            RazerMxicHeadsetService.SupportsBattery(0x0592) && !Mxic.IsSupported(0x0592) &&
            Mxic.UsesClass18Commands(0x059F) && RazerProtocol40HeadsetProtocol.UsesFeatureReportChannel(0x059F) &&
            !RazerProtocol40HeadsetProtocol.IsSupported(0x059F) && !RazerMxicHeadsetService.IsSupported(0xFFFF),
            "T3 battery, Airoha, class-18 feature and unknown products");
        Check(RazerProtocol40HeadsetProtocol.SupportsSidetone(0x05B9) && !Mxic.SupportsSidetone(0x05B9) &&
            RazerProtocol40HeadsetProtocol.SupportsTouchControls(0x0A61) && !RazerProtocol40HeadsetProtocol.SupportsTouchControls(0x0A64),
            "protocol40 sidetone and touch are not shared across dialects");

        static void Golden(byte[] report, string hex, int xorStart = -1)
        {
            var expected = new byte[64];
            Convert.FromHexString(hex).CopyTo(expected, 0);
            if (xorStart >= 0)
                for (var i = xorStart; i < 62; i++) expected[62] ^= expected[i];
            Check(report.AsSpan().SequenceEqual(expected), $"MXIC/Valkyrie report: {hex}");
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"MXIC/Valkyrie expected {typeof(T).Name}.");
        }

        Golden(Mxic.CreateRemoteMode(true), "028007000050410E0002E101");
        Golden(Mxic.CreateRequest(Mxic.GetBattery), "02800800005041080003210000");
        Golden(Mxic.CreateSetEqGroup(2), "028009000050410800049D000102");
        Golden(Mxic.CreateSetSidetoneVolume(0x0539, 70), "01800950410808049900010A");
        Golden(Mxic.CreateSetMicMute(true, 1), "0180095041080804E9000101");
        Reject<ArgumentException>(() => Mxic.CreateRequest(new byte[55], reportId: 1));
        Reject<InvalidDataException>(() => Mxic.ReadBatteryPercent([101]));
        Check(Mxic.ReadSidetonePercent([10]) == 67 && Valkyrie.ReadBatteryPercent([101]) == 100,
            "MXIC volume and separate battery policies");

        byte[] stream = [0x4F, 2, 0, 0xAA, 0x50, 0x49, 0, 0, 0, 0, 0, 0, 4, 0, 0x2A, 1, 1, 0,
            0x50, 0x49, 0, 0, 0, 0, 0, 0, 4, 0, 0x21, 1, 1, 86];
        Check(Mxic.TryReadValue(stream, Mxic.BatteryHeader, out var battery) && battery is [86] &&
            !Mxic.TryReadValue(stream.AsSpan(0, stream.Length - 1), Mxic.BatteryHeader, out _),
            "PI stream: optional status, noise, unrelated response, truncation");
        byte[] mabel = [1, 0, 14, 0x50, 0x49, 0, 0, 0, 0, 0, 0, 6, 0, 2, 1, 24, 8, 0, 0];
        Check(!Mxic.TryReadValue(mabel, 1, Mxic.FirmwareHeader, out _) &&
            Mxic.TryReadMabelT1Value(mabel, Mxic.FirmwareHeader, out var first, out var remaining) &&
            first is [8] && remaining == 2 &&
            !RazerMxicWire.TryContinue([1, 0, 1, 7, 6], first, remaining, out _) &&
            RazerMxicWire.TryContinue([1, 0, 2, 7, 6], first, remaining, out var complete) && complete is [8, 7, 6],
            "Mabel uses declared fragment length and a single matched continuation");
        mabel[12] = 1;
        Check(!Mxic.TryReadMabelT1Value(mabel, Mxic.FirmwareHeader, out _, out _), "Mabel LE16 continuation overflow");
        mabel[2] = 64;
        Check(!Mxic.TryReadMabelT1Value(mabel, Mxic.FirmwareHeader, out _, out _), "Mabel packet overflow");

        byte[] bands = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        Golden(Valkyrie.CreateGetBattery(), "02006000000004000000210000", 0);
        Golden(Valkyrie.CreateSetEqBands(bands, true), "0200600000000F00000095000B000102030405060708090A", 0);
        Golden(Valkyrie.CreateSetEqBands(bands, false), "0200600000000E00000095000A0102030405060708090A", 0);
        Golden(Valkyrie.CreateRequest(RazerMxicWire.Request("set-hardware-eq"), [1], 0x61, 0x80),
            "020061000000050000809E000101", 0);
        Reject<ArgumentException>(() => Valkyrie.CreateRequest([1, 2]));
        Reject<ArgumentException>(() => Valkyrie.CreateRequest([1, 2, 3], new byte[50]));
        var response = new byte[64];
        Convert.FromHexString("020260000000000000002101FF52").CopyTo(response, 0);
        Check(Valkyrie.TryReadResponse(response, Valkyrie.BatteryHeader, out var status, out var data) &&
            Valkyrie.IsSuccess(status) && data is [82] && Valkyrie.IsResend(1) && Valkyrie.IsResend(3) &&
            !Valkyrie.IsResend(5) && !Valkyrie.TryReadResponse(response, [0x21, 1, 52], out _, out _) &&
            !Valkyrie.TryReadResponse(response, Valkyrie.BatteryHeader, 0x61, out _, out _) &&
            !Valkyrie.TryReadResponse(response, Valkyrie.ChargingHeader, out _, out _),
            "Valkyrie reply uses expected length, not CRC or echoed length");
        var io = new MxicQaOdessaTransport();
        var service = new RazerValkyrieHeadsetService(io, 0x0565);
        try
        {
            Check(service.TryReadBatteryPercentAsync().GetAwaiter().GetResult() == 82 &&
                service.TryReadBatteryPercentAsync().GetAwaiter().GetResult() == 82 && io.Reports.Count == 3,
                "Odessa retry and subsequent query");
            Golden(io.Reports[0], "02006100000004000080210000", 0);
            Golden(io.Reports[1], "02006100000004000080210000", 0);
            Golden(io.Reports[2], "02006200000004000080210000", 0);
        }
        finally { service.DisposeAsync().GetAwaiter().GetResult(); }

        Golden(RazerMxicHeadsetService.CreateValkyrieT3BatteryRead(), "07000100000001078002", 3);
        Golden(Mxic.CreateGetEqBandsClass18(), "0200600000000C18810001", 3);
        Golden(Mxic.CreateGetEqBandsValkyrie(), "0700010000000218810001", 3);
        Golden(Mxic.CreateGetEqBandsJoliet(), "0700010000000C18810100", 3);
        Golden(Mxic.CreateSetEqBandsJoliet(4, bands), "0700010000000E1801010100040102030405060708090A", 3);
        Golden(Mxic.CreateSetBassJoliet(72), "0700010000000208070048", 3);
        Golden(Mxic.CreateGetSidetone(0x05B3), "070001000000031884000300", 3);
        Golden(Mxic.CreateGetAudioDnd(0x057C), "0700010000000218850000", 3);
        var route = RazerMxicWire.For(0x05AD).Feature!;
        Reject<ArgumentOutOfRangeException>(() => route.Profile.Create(15, 1, new byte[54]));
        byte tx = 31;
        var source = Mxic.CreateGetEqPresetValkyrie();
        var request = source.ToArray();
        route.Prepare(request, ref tx);
        Golden(request, "0700610000000218800001", 3);
        var ack = request.ToArray();
        ack[1] = 4;
        ack[6] = 4;
        Check(route.Extract(request, ack, []) is null && tx == 1,
            "T3 retry status and transaction wrap");
        ack[1] = 5;
        Check(route.Extract(source, ack, []) is null, "stale T3 failure is not a command failure");
        Reject<InvalidOperationException>(() => route.Extract(request, ack, []));
        ack[1] = 2;
        ack[12] = 3;
        Check(route.Extract(request, ack, [0, 1]) is [0, 3] && route.Extract(request, [.. ack, 0], []) is null,
            "T3 getter strips selectors, requires exact report length and ignores reply CRC");
        ack[6] = 54;
        Reject<InvalidDataException>(() => route.Extract(request, ack, []));
        var preserved = source.ToArray();
        RazerMxicWire.For(0x05B3).Feature!.Prepare(preserved, ref tx);
        Check(RazerMxicWire.For(0x0592).Feature is null && RazerMxicWire.For(0x0A61).Feature is null &&
            !RazerProtocol40HeadsetProtocol.UsesFeatureReportChannel(0x05AD) &&
            preserved[2] == 2,
            "interrupt-only, bank-preserving and fixed-bank routes remain distinct");
        Check(!Mxic.SupportsAnc(0x0555) && !Valkyrie.SupportsAnc.Contains(0x0568) &&
            Valkyrie.SupportsAnc.Contains(0x0579) && !RazerMxicHeadsetService.SupportsBattery(0x057C) &&
            RazerMxicHeadsetService.SupportsBattery(0x05B3), "MXIC/Valkyrie device gates");
    }

    private sealed class MxicQaOdessaTransport : IRazerHeadsetHidTransport
    {
        internal List<byte[]> Reports { get; } = [];
        public Task<byte[]?> QueryAsync(byte[] report, Func<byte[], bool> isMatch, CancellationToken cancellationToken)
        {
            Reports.Add(report.ToArray());
            var reply = report.ToArray();
            reply[1] = Reports.Count == 1 ? (byte)3 : (byte)2;
            reply[11] = 1;
            reply[13] = 82;
            return Task.FromResult(isMatch(reply) ? reply : null);
        }
        public Task SendAsync(byte[] report, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
