#if DEBUG
using Microsoft.UI.Xaml;
using OpenSynapse.Core.DevicePacks;
using static OpenSynapse.App.OfflineMouseQa;

namespace OpenSynapse.App;

internal static class LogitechHidPlusProtocolQa
{
    private const string Wired = "logitech-g502-wired";

    // Public observations reduced to a header and fields, with distinct software IDs per transaction.
    private static byte[] Frame(string hex)
    {
        var prefix = Convert.FromHexString(hex);
        var data = new byte[prefix[0] == 0x10 ? 7 : 20];
        prefix.CopyTo(data, 0);
        return data;
    }

    private static Func<byte[], byte[]> Frames(params (string Request, string Response)[] steps)
    {
        var i = 0;
        return request =>
        {
            if (i >= steps.Length || !request.SequenceEqual(Frame(steps[i].Request)))
                throw new InvalidOperationException($"Unexpected HID++ request {i}: {Convert.ToHexString(request)}");
            return Frame(steps[i++].Response);
        };
    }

    // G502 X C099: Solaar indices 18/19 and displayed 1600 DPI, 1 ms. The default is deliberately different.
    private static Func<byte[], byte[]> Cable() => Frames(
        ("10FF0008220100", "11FF0008120002"), ("10FF1229000000", "11FF12290006400320"),
        ("10FF000A806000", "11FF000A130000"), ("10FF131B000000", "11FF131B01"));

    private static Func<byte[], byte[]> G305() => Frames(
        ("10010008220100", "110100081A0001"), ("10011A29000000", "11011A29000C800320"),
        ("1001000A806000", "1101000A090000"), ("1001091B000000", "1101091B01"),
        ("1001000C100000", "1101000C050000"), ("1001050D000000", "1101050D5A3200"));

    private static Func<byte[], byte[]> Extended() => Frames(
        ("10010008220200", "11010008070000"), ("10010759000000", "1101075900064006400640FFFF00"),
        ("1001000A806100", "1101000A0C0000"), ("10010C2B010000", "11010C2B03"),
        ("1001000C100400", "1101000C060005"), ("1001061D000000", "1101061D450400"));

    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        const string declarative = HidReportDpiQa.Sample;
        DevicePackImportQa.RejectProtocol(declarative, "\"fromOffset\": 4", "\"fromOffset\": 20", "integer-range");
        DevicePackImportQa.RejectProtocol(declarative, "\"offset\": 2, \"fromOffset\": 4", "\"offset\": 0, \"fromOffset\": 4", "integer-range");
        var sample = await qa.ImportAsync(declarative);
        Check(sample.Fixtures.Single(f => f.Id == "resolved-again").State?.CurrentDpi == (7000, 7000), "data-driven changing indices");
        await qa.ShowAsync(sample, Cable(),
            declarative, m => m.SummaryText == "当前 DPI · 1600 × 1600" &&
            m.DpiStagesVisibility == Visibility.Collapsed && !m.IsBatteryAvailable && m.PollingRateText == "1000 Hz");

        var wired = await qa.ImportAsync(Wired);
        Check(wired.Fixtures is [{ State.CurrentDpi: (1600, 1600) }, { Id: "set-dpi", State: null },
            { Id: "set-rate", State: null }], "L2 embedded vectors");
        var cable = (LogitechHidPlusProtocol)wired.OfflineProtocol!;
        await qa.ShowAsync(wired, Cable(), Wired, m => m.SummaryText == "当前 DPI · 1600 × 1600" &&
            m.DpiStagesVisibility == Visibility.Collapsed && !m.IsBatteryAvailable && m.PollingRateText == "1000 Hz");
        // Moving the feature table on the next pass must not reuse C099 indices or the default DPI.
        var shifted = cable.Replay(Frames(("10FF0008220100", "10FF00080A0001"), ("10FF0A29", "11FF0A29001B580320"),
            ("10FF000A806000", "11FF000A0D"), ("10FF0D1B", "10FF0D1B010000")));
        Check(shifted is { CurrentDpi: (7000, 7000), PollingRate: 1000, Stages: null }, "C332 moved indices");
        Check(cable.EncodeCurrentDpi(Cable(), 1250, 1250).SequenceEqual(Frame("10FF12390004E2")), "x2201 set");
        Check(cable.EncodePolling(Frames(("10FF00088060", "11FF000813")), 250).SequenceEqual(Frame("10FF132904")), "x8060 set");
        Check(cable.Replay(Alter(Cable(), 3, 4, 5)).PollingRate == 200, "x8060 5 ms interval");
        Reject(() => cable.EncodePolling(Cable(), 200), "hz"); // Readable on the wire, not advertised by this pack.
        Reject(() => cable.EncodeCurrentDpi(Cable(), 1250, 1200), "x");
        Reject(() => cable.EncodeCurrentDpi(Cable(), 1251, 1251), "x");
        Reject(() => cable.EncodePolling(Cable(), 2000), "hz");
        Reject(() => cable.ReplayAt(1, Cable()), "address");
        Reject(() => cable.Replay(_ => [0x11, 255, 0, 8]), "hidpp.length");
        Reject(() => cable.Replay(_ => new byte[20]), "hidpp.report");
        Reject(() => cable.Replay(_ => Frame("1101000812")), "hidpp.address");
        Reject(() => cable.Replay(_ => Frame("11FFFF000802")), "hidpp.error");
        Reject(() => cable.Replay(_ => Frame("11FF000012")), "hidpp.transaction");
        Reject(() => cable.Replay(_ => Frame("11FF000800")), "hidpp.feature-index");
        Reject(() => cable.Replay(_ => Frame("11FF00081200FF")), "hidpp.feature-version");
        Reject(() => cable.Replay(Alter(Cable(), 1, 3, 0x28)), "hidpp.transaction");
        Reject(() => cable.Replay(Alter(Cable(), 1, 4, 1)), "hidpp.sensor");
        Reject(() => cable.Replay(Alter(Cable(), 1, 6, 0x41)), "hidpp.dpi");
        Reject(() => cable.Replay(Alter(Cable(), 2, 4, 18)), "hidpp.feature-index");
        Reject(() => cable.Replay(Alter(Cable(), 3, 4, 3)), "hidpp.rate");
        DevicePackImportQa.RejectProtocol(Wired, "2201", "2205", "unsupported-feature");
        DevicePackImportQa.RejectProtocol(Wired, "u16be", "u16le", "unsupported-value");
        DevicePackImportQa.RejectProtocol(Wired, "polling-rate.set", "dpi-stages.set", "unknown-field");

        DevicePackImportQa.RejectProtocol(Wired, "\"softwareId\": 8", "\"softwareId\": 11", "integer-range");
        DevicePackImportQa.RejectProtocol(Wired, "\"deviceIndex\": 255", "\"deviceIndex\": 7", "device-index");
        DevicePackImportQa.RejectProtocol(Wired, "\"function\": 3", "\"function\": 4", "integer-range");
        var small = await qa.ImportAsync("logitech-g305");
        await qa.ShowAsync(small, G305(), "logitech-g305", m => m.Editor.State.CurrentDpi == (3200, 3200) &&
            m.BatteryPercent is null && m.BatteryText == "满电" && m.PollingRateText == "1000 Hz");
        var g305 = (LogitechHidPlusProtocol)small.OfflineProtocol!;
        foreach (var (raw, level) in new (byte, PackChargeLevel)[]
        {
            (10, PackChargeLevel.Critical), (11, PackChargeLevel.Low), (29, PackChargeLevel.Low),
            (30, PackChargeLevel.High), (80, PackChargeLevel.High), (81, PackChargeLevel.Full),
        })
            Check(g305.Replay(Alter(G305(), 5, 4, raw)) is { ChargeLevel: var actual, BatteryPercent: null } && actual == level,
                "coarse battery boundary " + raw);
        Check(g305.Replay(Alter(Alter(G305(), 5, 4, 0), 5, 6, 4)) is { Charging: true, HasBatteryReading: false },
            "x1000 zero while charging");
        Check(g305.Replay(Alter(Alter(G305(), 5, 4, 10), 5, 6, 3)) is { Charging: false, ChargeLevel: PackChargeLevel.Full },
            "x1000 fully charged status");
        DevicePackImportQa.RejectProtocol("logitech-g305", "\"1000\"", "\"1004\"", "unsupported-feature");
        Reject(() => g305.ReplayAt(2, _ => Frame("110100081A0001")), "hidpp.address");
        Reject(() => g305.ReplayAt(0xff, G305()), "address");
        var slotOne = G305();
        var nested = false;
        var slotTwo = g305.ReplayAt(2, request =>
        {
            Check(request[1] == 2, "receiver slot leaked between overlapping plans");
            if (!nested)
            {
                nested = true;
                Check(g305.Replay(G305()).CurrentDpi == (3200, 3200), "nested replay");
            }
            request[1] = 1;
            var response = slotOne(request);
            response[1] = 2;
            return response;
        });
        Check(nested && slotTwo.ChargeLevel == PackChargeLevel.Full, "slot-local feature indices");
        var g604 = await qa.ImportAsync("logitech-g604");
        Check(g604.OfflineProtocol!.Replay(Frames(
            ("100100082201", "110100080C0001"), ("10010C29", "11010C29000CB20320"),
            ("1001000A8060", "1101000A0B"), ("10010B1B", "11010B1B01"),
            ("1001000C1000", "1101000C06"), ("1001060D", "1101060D5A3200"))) is
            { CurrentDpi: (3250, 3250), ChargeLevel: null, BatteryPercent: 90 }, "G604 mileage");
        var pro = await qa.ImportAsync("logitech-g-lightspeed");
        Check(pro.OfflineProtocol!.Replay(Frames(
            ("100100082201", "110100080C"), ("10010C29", "11010C29000640"),
            ("1001000A8060", "1101000A0B"), ("10010B1B", "11010B1B02"))) is
            { CurrentDpi: (1600, 1600), PollingRate: 500, HasBatteryReading: false }, "Voltage is not a percent");
        var plus = await qa.ImportAsync("logitech-g-unified");
        Check(plus.OfflineProtocol!.Replay(Frames(
            ("100100082201", "11010008070002"), ("10010729", "11010729000320"),
            ("1001000A8060", "1101000A0D"), ("10010D1B", "11010D1B01"),
            ("1001000C1004", "1101000C060003"), ("1001061D", "1101061D4D0400"))) is
            { CurrentDpi: (800, 800), BatteryPercent: 77, PollingRate: 1000 }, "G502 X PLUS");
        var extended = await qa.ImportAsync("logitech-g-extended");
        await qa.ShowAsync(extended, Extended(), "logitech-g-extended", m => m.Editor.State is
            { CurrentDpi: (1600, 1600), PollingRate: 1000, BatteryPercent: 69, Charging: false });
        var xy = (LogitechHidPlusProtocol)extended.OfflineProtocol!;
        Check(xy.Replay(Alter(Extended(), 1, 10, 0x72)).CurrentDpi == (1600, 1650), "x2202 Y offset");
        Check(xy.EncodeCurrentDpi(Alter(Extended(), 1, 13, 3), 800, 1200).SequenceEqual(Frame("1101076A00032004B003")),
            "x2202 long DPI command lost lift-off");
        Check(xy.EncodePolling(Frames(("100100088061", "110100080C")), 500).SequenceEqual(Frame("10010C3902")), "x8061 set");
        Reject(() => xy.Replay(Frames(("100100082202", "1101000807"), ("10010759", "10010759000640"))), "hidpp.extended-dpi");
        Reject(() => xy.EncodeCurrentDpi(Alter(Extended(), 1, 13, 4), 800, 1200), "hidpp.extended-dpi");
        Check(xy.Replay(Alter(Extended(), 3, 4, 6)).PollingRate == 8000, "x8061 rate index");
        Check(xy.Replay(Alter(Extended(), 5, 6, 3)) is { BatteryPercent: 69, Charging: false }, "x1004 keeps percent");
        DevicePackImportQa.RejectProtocol("logitech-g-extended", "\"y\": 9", "\"y\": 7", "integer-range");
        DevicePackImportQa.RejectProtocol("logitech-g-extended", "\"argument\": 1", "\"argument\": 0", "integer-range");
        Reject(() => xy.Replay(Alter(Extended(), 3, 4, 7)), "hidpp.rate");
        Reject(() => xy.Replay(Alter(Extended(), 5, 5, 3)), "hidpp.battery");
        Reject(() => xy.Replay(Alter(Extended(), 5, 6, 5)), "hidpp.battery");

        var legacy = await qa.ImportAsync("logitech-mx-legacy");
        Check(legacy.OfflineProtocol!.Replay(Frames(("100100082201", "110100080B0001"), ("10010B29", "11010B290003E803E8"))) is
            { CurrentDpi: (1000, 1000), PollingRate: null, Stages: null }, "MX Master 2S");
        var unified = await qa.ImportAsync("logitech-mx-unified");
        Check(unified.OfflineProtocol!.Replay(Frames(
            ("100200082201", "11020008140002"), ("10021429", "110214290007D003E8"),
            ("1002000A1004", "1102000A090005"), ("1002091B", "1102091B280400"))) is
            { CurrentDpi: (2000, 2000), BatteryPercent: 40, PollingRate: null }, "MX Master 4 slot two");
        var ble = await qa.ImportAsync("logitech-mx-ble");
        Reject(() => ble.OfflineProtocol!.Replay(_ => Frame("10FF00080D0002")), "hidpp.report");
        Check(ble.OfflineProtocol!.Replay(Frames(
            ("11FF00082201", "11FF00080D0002"), ("11FF0D29", "11FF0D290003E803E8"),
            ("11FF000A1004", "11FF000A080003"), ("11FF081B", "11FF081B2D0400"))) is
            { CurrentDpi: (1000, 1000), BatteryPercent: 45, PollingRate: null }, "MX Master 3S long reports");
    }

    private static Func<byte[], byte[]> Alter(Func<byte[], byte[]> reply, int step, int offset, byte value)
    {
        var i = 0;
        return request =>
        {
            var response = reply(request);
            if (i++ == step) response[offset] = value;
            return response;
        };
    }

    private static void Check(bool result, string label)
    {
        if (!result) throw new InvalidOperationException("Logitech HID++: " + label);
    }
}
#endif
