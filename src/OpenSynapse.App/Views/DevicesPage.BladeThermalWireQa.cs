#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyBladeThermalWireData()
    {
        Frame(BladeThermalProtocol.CreateGetFanIdListRequest(), "5080");
        Frame(BladeThermalProtocol.CreateGetCurrentSpeedRequest(1), "03880101");
        Frame(BladeThermalProtocol.CreateGetAdvancedFanModeRequest(2), "03870102");
        Frame(BladeThermalProtocol.CreateGetFanDutyCycleRequest(3, 1), "038D0301");
        Frame(BladeThermalProtocol.CreateGetFanInformationRequest(), "0C83");
        Frame(BladeThermalProtocol.CreateGetThermalReadingRequest(), "5085");
        Frame(BladeFanProtocol.CreateGetTargetRequest(1), "03810101");
        Frame(BladeFanProtocol.CreateSetTargetRequest(2, 5400), "0301010236");
        Frame(BladeThermalWriteProtocol.CreateSetFanDutyCycleRequest(1, 2, 100), "030D010264");
        Frame(BladeThermalWriteProtocol.CreateSetFanModeRequest(1, 2, 7, 9), "040201020709");
        Frame(BladeThermalWriteProtocol.CreateSetAdvanceFanModeRequest(1, 2, 7), "0307010207");
        Frame(BladeThermalWriteProtocol.CreateSetFanTableRequest(1, 2, 3, [new(40, 0x1234), new(70, 0x5678)]),
            "5004010203281234465678FF");
        var table = BladeThermalWriteProtocol.CreateSetFanTableRequest(1, 2, 3, new BladeThermalFanTableStage[25]);
        Check(table[87] == 255 && table[88] == 0, "Blade table terminator and padding");
        Reject<ArgumentException>(() => BladeThermalWriteProtocol.CreateSetFanTableRequest(1, 2, 3, new BladeThermalFanTableStage[26]));
        Reject<ArgumentOutOfRangeException>(() => BladeFanProtocol.CreateSetTargetRequest(1, 2050));
        Reject<ArgumentOutOfRangeException>(() => BladeThermalWriteProtocol.CreateSetFanDutyCycleRequest(1, 2, 101));
        Check(BladeFanProtocol.ParseTarget(Reply("0381000010"), 1) == 0, "Blade idle target is automatic");
        Check(BladeThermalProtocol.ParseCurrentSpeedRpm(Reply("0388000237"), 2) == 5500, "Blade live boost");
        Reject<InvalidOperationException>(() => BladeThermalProtocol.ParseCurrentSpeedRpm(Reply("0388000037"), 2));
        Reject<InvalidOperationException>(() => BladeFanProtocol.ParseTarget(Reply("0381010236"), 1));
        Reject<InvalidOperationException>(() => BladeThermalProtocol.ParseThermalReading(Reply("508550")));
        Check(BladeThermalProtocol.ParseThermalReading(Reply("5085021020")).Values.SequenceEqual(new byte[] { 16, 32 }), "Blade raw temperatures");
        var info = BladeThermalProtocol.ParseFanInformation(Reply("0C83001234567809100120023603"));
        Check(info.Gpu == 0x1234 && info.FanUpdate == 0x7809 && info.MinimumFanSpeedRpm == 1600 &&
            info.DefaultFanSpeedRpm == 3200 && info.MaximumFanSpeedRpm == 5400, "Blade overlapping fan fields");
        var duty = Reply("038D010232");
        Check(BladeThermalWriteProtocol.MatchesReadBack(duty, 0x8D, [1, 2, 50]) &&
            !BladeThermalWriteProtocol.MatchesReadBack(duty, 0x8D, [1, 2, 49]) &&
            !BladeThermalWriteProtocol.MatchesReadBack(duty, 0x81, [1, 2, 50]), "Blade duty readback");
        duty[89] ^= 1;
        Check(!BladeThermalWriteProtocol.MatchesReadBack(duty, 0x8D, [1, 2, 50]), "Blade corrupt duty checksum");

        static byte[] Reply(string hex, byte status = 2)
        {
            var report = new byte[91];
            Convert.FromHexString("00001F000000" + hex.Insert(2, "0D")).CopyTo(report, 0);
            report[1] = status;
            for (int i = 3; i < 89; i++) report[89] ^= report[i];
            return report;
        }

        static void Frame(byte[] actual, string hex) => Check(actual.SequenceEqual(Reply(hex, 0)), "Blade thermal " + hex);
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Blade thermal expected " + typeof(T).Name);
        }
    }
}
#endif
