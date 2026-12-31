#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using KeysWire = OpenSynapse.Windows.Protocols.RazerKeyboardProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyKeyboardWireData()
    {
        var products = RazerKeyboardService.Products;
        Check(products.Count == 23 && products.First().Key == 0x02D0 && products.Last().Key == 0x02F4 &&
            products[0x02B3] == "Razer BlackWidow V4 Pro 75%" && !products.ContainsKey(0x02B4) &&
            RazerKeyboardService.IsSupported(0x02B4) && !RazerKeyboardService.IsSupported(0xFFFF),
            "keyboard model order and physical aliases");
        Check(RazerKeyboardService.SupportsBattery(new("qa", 0x02C2, "", 91, false)) &&
            !RazerKeyboardService.SupportsBattery(new("qa", 0x02D0, "", 91, true)) &&
            RazerKeyboardService.UsesLegacyChroma(0x02B4) && !RazerKeyboardService.UsesLegacyChroma(0x028E) &&
            RazerKeyboardService.UsesMatrixChroma(0x028E) && !RazerKeyboardService.UsesMatrixChroma(0x02B4) &&
            KeysWire.MultiKeyTableProducts.Contains(0x02E6) && !KeysWire.MultiKeyTableProducts.Contains(0x02F4),
            "keyboard battery, effect and mapping groups");

        const byte tx = 0x1F;
        foreach (var (actual, expected) in new (byte[], string)[]
        {
            (KeysWire.GetExtendedFirmware(tx), "040087"), (KeysWire.GetStandardFirmware(tx), "020081"),
            (KeysWire.GetSerialNumber(tx), "160082"), (KeysWire.GetSerialNumberAlt(tx), "000183"),
            (KeysWire.GetGameModeState(tx), "040088"), (KeysWire.SetGameModeState(tx, 3), "04000803"),
            (KeysWire.GetGameLedState(tx), "0303800008"), (KeysWire.SetGameLedState(tx, true), "030300000801"),
            (KeysWire.GetGameModeSelection(tx, 2), "0300DA02"), (KeysWire.SetGameModeSelection(tx, 2, 3), "02005A0203"),
            (KeysWire.SetGameModeSelection(tx, 2, 3, 5), "03005A020305"), (KeysWire.GetGameModeShortcuts(tx, 2), "0A00DD02"),
            (KeysWire.SetGameModeShortcuts(tx, 2, new(2, 4, 5), new(1, 6, 0), default), "0A005D02020405010600"),
            (KeysWire.GetActiveProfile(tx), "010584"), (KeysWire.GetBatteryLevel(tx), "020780"),
            (KeysWire.GetChargingStatus(tx), "020784"), (KeysWire.GetPollingRate(tx, 2), "0200C002"),
            (KeysWire.SetPollingRate(tx, 2, 8), "0200400208"), (KeysWire.GetProfilePollingRate(tx, 2), "02008E02"),
            (KeysWire.SetProfilePollingRate(tx, 2, 125), "02000E0208"),
        }) Check(actual.SequenceEqual(GoldenFeature(tx, expected)), $"keyboard {expected}");

        Check(KeysWire.ReadGameModeSelection(Reply("0200DA0203"), 2) == new KeysWire.GameModeSelection(2, 3, 0) &&
            KeysWire.ReadGameModeShortcuts(Reply("0A00DD02020405010600"), 2)[1] == new KeysWire.GameModeShortcut(1, 6, 0),
            "keyboard short selection and custom shortcuts");
        Reject(() => KeysWire.ReadGameModeSelection(Reply("0200DA0203"), 1));
        Reject(() => KeysWire.ReadGameModeShortcuts(Reply("0A00DD02030405010600"), 2));
        Check(KeysWire.ReadPollingRate(Reply("0100C00208")) == 1000 &&
            KeysWire.ReadProfilePollingRate(Reply("02008E0208")) == 125, "keyboard rate dialects");
        Reject(() => KeysWire.ReadProfilePollingRate(Reply("01008E0208")));
        Check(KeysWire.UsesDualLinkTransaction(0x02C9) && !KeysWire.UsesDualLinkTransaction(0x02B3) &&
            RazerKeyboardPollingCapabilities.ForProduct(0x02B3).Protocol == RazerKeyboardPollingProtocol.Profile &&
            RazerKeyboardPollingCapabilities.ForProduct(0x02C9).Rates[0] == 4000 &&
            RazerKeyboardPollingCapabilities.ForProduct(0x02F5).Rates[0] == 1000 &&
            RazerKeyboardPollingCapabilities.ForProduct(0x028D).Rates[0] == 8000 &&
            !RazerKeyboardPollingCapabilities.ForProduct(0xFFFF).IsSupported, "keyboard physical link admission");
        var overlay = KeysWire.MuteOverlay(tx, true).ToArray();
        Check(overlay.Length == 3 && overlay[0].Report.SequenceEqual(GoldenFeature(tx, "0503010018FF0000")) &&
            overlay[1].Report.SequenceEqual(GoldenFeature(tx, "030302001800")) &&
            overlay[2].Report.SequenceEqual(GoldenFeature(tx, "030300001801")) &&
            KeysWire.MuteOverlay(tx, false).Single().Report.SequenceEqual(GoldenFeature(tx, "030300001800")), "mute overlay release");
        var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x028D)!;
        var transactions = new Dictionary<string, byte>();
        foreach (var name in new[] { "fn_key_toggle", "get_keyswitch_optimization", "set_keyswitch_optimization_command1",
            "set_keyswitch_optimization_command2" }) transactions.Add("razer_chroma_misc_" + name, tx);
        device = device.WithCapabilitiesAndTransactions(device.SourceCapabilities, transactions);
        var (first, second) = KeysWire.SetOptimization(device, RazerHidKeyswitchOptimization.Typing);
        Check(KeysWire.FnPrimary(device, true).Report.SequenceEqual(GoldenFeature(tx, "0202060001")) &&
            KeysWire.GetOptimization(device).Report.SequenceEqual(GoldenFeature(tx, "040282")) &&
            first.Report.SequenceEqual(GoldenFeature(tx, "0402020014002800")) &&
            second.Report.SequenceEqual(GoldenFeature(tx, "050215010014002800")) &&
            KeysWire.ReadOptimization(Reply("04028200140028")) == RazerHidKeyswitchOptimization.Typing, "keyboard optimization");
        Reject(() => KeysWire.ReadOptimization(Reply("04028200140029")));

        static byte[] Reply(string hex)
        {
            var response = GoldenFeature(tx, hex);
            response[1] = 2;
            return response;
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted invalid keyboard data.");
        }
    }
}
#endif
