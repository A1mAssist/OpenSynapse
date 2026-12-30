#if DEBUG
using OpenSynapse.Windows.Protocols;
using Viper = OpenSynapse.Windows.Protocols.ViperProduct184Protocol;
using Obm = OpenSynapse.Windows.Protocols.ViperObmProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyViperWireData()
    {
        foreach (var (actual, expected) in new (byte[], string)[]
        {
            (Viper.CreateGetBatteryRequest(), "020780"),
            (Viper.CreateGetPollingRateRequest(), "010085"),
            (Viper.CreateSetPollingRateRequest(500), "01000502"),
            (Viper.CreateGetDpiRequest(), "07048500"),
            (Viper.CreateSetDpiRequest(450, 30000), "0704050001C27530"),
            (Viper.CreateGetDpiStagesRequest(), "50048601"),
            (Viper.CreateSetDpiStagesRequest(new(1, [new(1, 400, 450)])), "0A040601010100019001C2"),
            (Viper.CreateGetIdleTimeoutRequest(), "020783"),
            (Viper.CreateSetIdleTimeoutRequest(301), "020703012D"),
            (Viper.CreateGetLowBatteryThresholdRequest(), "010781"),
            (Viper.CreateSetLowBatteryThresholdRequest(5), "0107010D"),
            (Viper.CreateGetBatteryChemistryRequest(), "010794"),
            (ViperBatteryChemistryProtocol.CreateSetRequest(ViperBatteryChemistry.Lithium), "01071402"),
            (Obm.CreateGetMaximumProfilesRequest(), "01058A"),
            (Obm.CreateGetProfileCountRequest(), "010580"),
            (Obm.CreateGetProfileIdsRequest(), "500581"),
            (Obm.CreateGetButtonIdsRequest(), "500284"),
            (Obm.CreateGetAssignmentRequest(1, 96, ViperObmMappingMode.HyperShift), "0A028C016001"),
            (Obm.CreateSetAssignmentRequest(new(1, 4, 0, ViperObmFunctionId.KeyCode, [0, 9])), "0A020C01040002020009"),
        }) Check(actual.SequenceEqual(GoldenFeature(0x1F, expected)), $"Viper 184 {expected}");

        Check(Viper.ParseDpi(Reply("0704850001C27530")) == (450, 30000), "Viper asymmetric DPI");
        Reject<ArgumentOutOfRangeException>(() => Viper.CreateSetDpiRequest(451, 100));
        Reject<InvalidOperationException>(() => Viper.ParseDpi(Reply("0704850101C27530")));
        Reject<InvalidOperationException>(() => Viper.ParseIdleSeconds(Reply("020783012D")));
        var row = Obm.ParseAssignment(Reply("0A028C016001FF090102030405"), 1, 4, 0);
        Check(row.ButtonId == 4 && row.Mode == 0 && (byte)row.Function == 255 &&
            row.FunctionData.SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }), "Viper assignment context and raw function");
        Reject<InvalidOperationException>(() => Obm.ParseAssignment(Reply("0B028C010400"), 1, 4, 0));
        Reject<InvalidOperationException>(() => Obm.ParseAssignment(Reply("0A028C020400"), 1, 4, 0));
        Reject<ArgumentOutOfRangeException>(() => Obm.CreateSetAssignmentRequest(row));

        static byte[] Reply(string hex)
        {
            var frame = GoldenFeature(0x1F, hex);
            frame[1] = 2;
            return frame;
        }
        static void Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Viper expected {typeof(T).Name}");
        }
    }
}
#endif
