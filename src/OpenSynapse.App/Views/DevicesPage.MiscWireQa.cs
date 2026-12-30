#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using MouseWire = OpenSynapse.Windows.Protocols.RazerHidMouseProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyMiscWireData()
    {
        const string prefix = "razer_chroma_misc_";
        const string poll = prefix + "set_polling_rate2";
        var transactions = new Dictionary<string, byte>();
        foreach (var name in new[] { "get_dpi_stages", "get_battery_level", "get_active_profile", "set_time_to_dim",
            "set_auto_sleep", "set_idle_time", "set_chroma_tap", "set_gpu_card_detection", "set_low_battery_threshold",
            "set_battery_charge_limiter", "set_indicator_led_configuration", "set_indicator_leds_configuration",
            "set_profile_debounce_time", "set_scroll_smart_reel", "get_polling_rate2", "set_polling_rate2" })
            transactions.Add(prefix + name, 0x42);
        var fixedArgs = new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>();
        var device = new RazerHidDeviceDefinition(0x00A6, "QA", DeviceCategory.Mouse, new HashSet<string>(),
            16000, [1000], null, TimeSpan.Zero, transactions, fixedArgs, default, default,
            new Dictionary<string, IReadOnlyList<RazerHidCommandStep>> { [poll] = [new(3, 1), new(4, 2)] },
            new Dictionary<string, byte> { [prefix + "get_dpi_stages"] = 38, [poll] = 3 });
        Wire(MouseWire.GetDpiStages(device, 2), "get_dpi_stages", "26048602");
        Wire(MouseWire.GetBattery(device), "get_battery_level", "020780");
        Wire(MouseWire.GetActiveProfile(device)!, "get_active_profile", "010584");
        Wire(MouseWire.SetBatteryChargeLimiter(device, 80, true), "set_battery_charge_limiter", "010712D0");
        Wire(MouseWire.SetTimeToDim(device, 2, true, 300, 50), "set_time_to_dim", "05070B0201012C32");
        Wire(MouseWire.SetProfileDebounceTime(device, 1, 2, 3, 4, 5), "set_profile_debounce_time", "0502150102030405");
        Wire(MouseWire.SetIndicatorLedConfiguration(device, 3), "set_indicator_led_configuration", "01071003");
        Wire(RazerHidDongleIndicatorProtocol.Set(device, new(4, 2, 3)), "set_indicator_leds_configuration", "030715040203");
        Wire(MouseWire.SetSmartReel(device, true), "set_scroll_smart_reel", "5002170101");
        Wire(MouseWire.GetPollingRate(device, 5), "get_polling_rate2", "0200C005");
        var sequence = MouseWire.SetPollingRate(device, 1000, 5);
        Check(sequence.Count == 2, "polling sequence length");
        Wire(sequence[0], "set_polling_rate2", "0200400108", 3);
        Wire(sequence[1], "set_polling_rate2", "0200400208", 4);
        fixedArgs[poll] = [new byte[] { 7 }];
        Wire(MouseWire.SetPollingRate(device, 1000, 5).Single(), "set_polling_rate2", "0300400708");

        Wire(MouseWire.SetAutoSleep(device, true, 3), "set_auto_sleep", "0207080301");
        Wire(MouseWire.SetIdleTime(device, 900), "set_idle_time", "0207030384");
        Wire(MouseWire.SetLowBatteryThreshold(device, 5), "set_low_battery_threshold", "0107010D");
        Wire(MouseWire.SetGpuCardDetection(device, 4, 1), "set_gpu_card_detection", "030320040100");
        Wire(MouseWire.SetChromaTap(device, 3, 2, 1, 4), "set_chroma_tap", "040F1303020104");
        Check(MouseWire.ParseBatteryChargeLimiter(Reply("010792D0")) == (80, true) &&
            MouseWire.ParseBatteryChargeLimiter(Reply("01079251")) == (81, false), "charge flag is the high bit");
        Check(MouseWire.ParseBatteryPercent(Reply("0207800180")) == 50 &&
            !MouseWire.ParseCharging(Reply("0207840100")) && MouseWire.ParseLowBatteryThreshold(Reply("0107810D")) == 5 &&
            MouseWire.ParseAutoSleepEnabled(Reply("0207880001")) && MouseWire.ParseIdleSeconds(Reply("0207830384")) == 900 &&
            MouseWire.ParseTimeToDim(Reply("05078B0201012C32")) == new RazerHidTimeToDim(true, 300, 50), "power field offsets");
        Check(MouseWire.ParseMacroStorageInfo(Reply("0E068E123400010002000300040005ABCD")) ==
            new RazerHidMacroStorageInfo(0x1234, 1, 2, 3, 4, 5, 0xABCD), "macro storage words");
        Check(MouseWire.ParseGpuCardDetection(Reply("0303A0040107")) == new RazerHidGpuCardDetection(4, true, 7) &&
            MouseWire.ParseChromaTap(Reply("040F9303020104")) == new RazerHidChromaTap(3, 2, 1, 4) &&
            MouseWire.ParseProfileDebounceTime(Reply("0502950102030405")) == new RazerHidProfileDebounce(1, 2, 3, 4, 5) &&
            RazerHidDongleIndicatorProtocol.Parse(Reply("000795040203")) == new RazerHidIndicatorLedConfigurationV2(4, 2, 3),
            "profile and raw zero-size dongle fields");
        try
        {
            MouseWire.ParseTimeToDim(Reply("04078B0201012C"));
            throw new InvalidOperationException("Short dim response accepted.");
        }
        catch (InvalidDataException) { }

        static byte[] Reply(string hex)
        {
            var data = GoldenFeature(0x42, hex);
            data[1] = 2;
            return data;
        }

        static void Wire(RazerHidRequest request, string operation, string hex, byte transaction = 0x42) =>
            Check(request.BuilderName == prefix + operation && request.Report.SequenceEqual(GoldenFeature(transaction, hex)),
                $"misc command: {operation} {hex}");
    }

    private static byte[] GoldenFeature(byte transaction, string hex)
    {
        var frame = new byte[91];
        frame[2] = transaction;
        var wire = Convert.FromHexString(hex);
        wire.CopyTo(frame, 6);
        foreach (var value in wire) frame[89] ^= value;
        return frame;
    }
}
#endif
