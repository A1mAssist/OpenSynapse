#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Modern = OpenSynapse.Windows.Protocols.RazerChromaStandardProtocol;
using Legacy = OpenSynapse.Windows.Protocols.RazerLegacyChromaProtocol;
using Tables = OpenSynapse.Windows.Protocols.RazerLedTableProtocol;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static void VerifyChromaWireData()
    {
        const byte tx = 0xAC;
        static byte[] Frame(string tuple, byte status = 2, byte transaction = tx)
        {
            var report = new byte[91];
            report[1] = status;
            report[2] = transaction;
            Convert.FromHexString(tuple).CopyTo(report, 6);
            foreach (var value in report.AsSpan(3, 86)) report[89] ^= value;
            return report;
        }
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException($"Chroma QA failed: {name}.");
        }
        static byte[] Request(byte[] actual, string tuple)
        {
            Check(actual.SequenceEqual(Frame(tuple, 0)), tuple);
            return actual;
        }
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Chroma QA accepted {name}.");
        }

        byte[] colors = [1, 2, 3, 4, 5, 6];
        Request(Modern.GetEffect(tx), "0210830000");
        Request(Modern.GetEffect(tx, 3, 4), "0210830304");
        Request(Modern.SetEffect(tx, RazerChromaEffect.Starlight, colors, 2, 9, 3, 4), "0C1003030407020902010203040506");
        Request(Modern.SetEffect(tx, RazerChromaEffect.Off, []), "061003");
        Request(Modern.GetBrightness(tx), "0210850001");
        Request(Modern.GetBrightness(tx, 3, 4), "0210850304");
        Request(Modern.SetBrightness(tx, 128, 3, 4), "031005030480");
        Request(Modern.GetBatteryLevel(tx), "020780");
        Request(Modern.GetChargingStatus(tx), "020784");
        Request(Modern.GetFirmware(tx), "040087");
        Request(Modern.GetSerialNumber(tx), "160082");
        var current = Modern.ReadEffect(Frame("0A108307020902010203040506"));
        Check(current.Effect == RazerChromaEffect.Starlight && current.Flags == 2 && current.Rate == 9 &&
            current.Colors.SequenceEqual(colors), "unprefixed effect reply");
        Check(Modern.ReadBrightnessPercent(Frame("01108580")) == 50 && Modern.ToBrightnessLevel(50) == 127 &&
            Modern.ReadBatteryPercent(Frame("02078001FE")) == 99 && Modern.ReadCharging(Frame("0207840001")), "level rounding");
        Check(Modern.ReadFirmware(Frame("0400870304AABB")) == new Version(3, 4) &&
            Modern.ReadSerialNumber(Frame("16008220414243FF44")) == "ABC", "version and printable serial");
        Reject<InvalidDataException>(() => Modern.ReadEffect(Frame("061083010001010203")), "truncated colors");
        Reject<InvalidDataException>(() => Modern.ReadCharging(Frame("01078400")), "short battery reply");
        Reject<InvalidDataException>(() => Modern.ReadFirmware(Frame("510087")), "oversize reply");
        Reject<ArgumentException>(() => Modern.SetEffect(tx, RazerChromaEffect.Static, [1, 2]), "partial RGB");
        Reject<ArgumentOutOfRangeException>(() => Modern.SetEffect(tx, (RazerChromaEffect)255, []), "unknown effect");

        Request(Legacy.GetEffect(tx), "500F820100");
        Request(Legacy.GetRegionIds(tx), "500F80");
        Request(Legacy.GetDirectBrightness(tx, 3, 4), "030F840304");
        Request(Legacy.SetDirectBrightness(tx, 50, 3, 4), "030F0403047F");
        Request(Legacy.GetPerLedBrightness(tx, 3, 4), "0303830304");
        Request(Legacy.SetPerLedBrightness(tx, 3, 4, 50), "030303030480");
        Request(Legacy.SetEffect(tx, RazerChromaEffect.Breathing, colors, 3, 4, rate: 9), "0C0F02030402020902010203040506");
        Request(Legacy.SetEffect(tx, RazerChromaEffect.Wave, []), "060F02010004010000");
        Request(Legacy.SetEffect(tx, RazerChromaEffect.Starlight, [1, 2, 3], flags: 0), "090F02010007000001010203");
        Request(Legacy.SetMatrixEffect(tx, RazerChromaEffect.Breathing, colors), "08030A0302010203040506");
        Request(Legacy.SetCustomFrameMode(tx), "0C0F02000008");
        var old = Legacy.ReadEffect(Frame("0C0F82030402020902010203040506"));
        Check(old.EffectId == 2 && old.Flags == 2 && old.Rate == 9 && old.Colors.SequenceEqual(colors), "prefixed effect reply");
        Check(Legacy.ReadFirstRegionId(Frame("050F800A01020304")) == 10 && Legacy.ReadFirstRegionId(Frame("040F800A")) is null,
            "complete region records only");
        Check(Legacy.ReadRegionIds(Frame("0B0F800001020304040102030409")).SequenceEqual(new byte[] { 0, 4 }),
            "skip partial trailing region");
        Check(Legacy.ReadDirectBrightnessPercent(Frame("030F84030480")) == 51 &&
            Legacy.ReadPerLedBrightnessPercent(Frame("030383030480")) == 50, "opposite legacy rounding");
        Reject<ArgumentOutOfRangeException>(() => Legacy.SetEffect(tx, RazerChromaEffect.Fire, []), "legacy software effect");
        Reject<InvalidDataException>(() => Legacy.ReadEffect(Frame("500F82030402020903")), "third color");
        Reject<InvalidDataException>(() => Legacy.ReadEffect(Frame("050F82")), "short effect");
        Reject<InvalidDataException>(() => Legacy.ReadFirstRegionId(new byte[90]), "wrong frame length");

        var colorTable = Request(Tables.CreateGetColorTableRequest(tx, 3, 4), "50038E0304");
        Request(Tables.CreateSetColorTableRequest(tx, new(3, 4, 2, colors)), "50030E030402010203040506");
        var table = Tables.ParseColorTable(Frame("50038E030402010203040506" + new string('0', 140) + "7F"), colorTable);
        Check(table is { LedClass: 3, LedId: 4, ColorCount: 2, ColorPayload.Length: 77 } &&
            table.ColorPayload.AsSpan(0, 6).SequenceEqual(colors) && table.ColorPayload[^1] == 127, "full LED table tail");
        var rgb = Request(Tables.CreateGetRgbMaxRequest(tx, 3, 4), "0603880304");
        RazerLedRgbMaxValue limits = new(3, 4, 1, 2, 3, 4);
        Request(Tables.CreateSetRgbMaxRequest(tx, limits), "060308030401020304");
        Check(Tables.ParseRgbMax(Frame("060388030401020304"), rgb) == limits, "LED limits");
        RazerSleepLedState sleep = new(3, 4, 1, 9);
        var setSleep = Request(Tables.CreateSetSleepLedStateRequest(tx, sleep), "04032103040109");
        Check(Tables.ParseSleepLedState(Frame("04032103040109"), setSleep) == sleep, "sleep LED");
        Reject<ArgumentOutOfRangeException>(() => Tables.CreateSetColorTableRequest(tx, new(3, 4, 2, new byte[78])), "oversize LED table");
        Reject<InvalidOperationException>(() => Tables.ParseRgbMax(Frame("0503880304"), rgb), "short LED limits");
        Reject<InvalidOperationException>(() => Tables.ParseRgbMax(Frame("0603080304"), rgb), "wrong limits command");
        var stripes = Request(Tables.CreateGetChromaStripeLedNumberRequest(tx, 2), "050F8802");
        Request(Tables.CreateSetChromaStripeLedNumberRequest(tx, 2, [10, 11, 12]), "050F08020A0B0C00");
        Request(Tables.CreateGetChromaStripeLedNumberRequest(tx, 39), "4F0F8827");
        Request(Tables.CreateGetChromaStripeLedNumberRequest(tx, 0), "010F8800");
        var entries = Tables.ParseChromaStripeLedNumbers(Frame("050F88020A0B0C0D"), stripes);
        Check(entries is [{ Index: 0, RegionId: 26, LedNumber: 11 }, { Index: 1, RegionId: 27, LedNumber: 13 }], "stripe pairs");
        Reject<ArgumentOutOfRangeException>(() => Tables.CreateGetChromaStripeLedNumberRequest(tx, 40), "stripe count overflow");
        Reject<ArgumentOutOfRangeException>(() => Tables.CreateSetChromaStripeLedNumberRequest(tx, 1, [1, 2, 3]), "extra stripe data");
        Reject<InvalidOperationException>(() => Tables.ParseChromaStripeLedNumbers(Frame("050F8803"), stripes), "inconsistent stripe count");
        Reject<InvalidOperationException>(() => Tables.ParseChromaStripeLedNumbers(Frame("050F8802", transaction: 7), stripes), "stale transaction");
        Reject<InvalidOperationException>(() => Tables.ParseChromaStripeLedNumbers(Frame("050F8802", 5), stripes), "failed status");
        var corrupt = Frame("050F8802");
        corrupt[89] ^= 1;
        Reject<InvalidOperationException>(() => Tables.ParseChromaStripeLedNumbers(corrupt, stripes), "stripe checksum");

        Request(RazerMatrixWire.Standard.Encode(RazerHidLightingEffect.Reactive).Create(tx), "05030A0200000000");
        Check(RazerChromaWire.ReadLightingBrightness("razer_chroma_misc_get_dock_brightness", Frame("0107825A")) == 90 &&
            RazerChromaWire.ReadLightingBrightness("razer_chroma_misc_get_blade_brightness", Frame("020E84015A")) == 90 &&
            RazerChromaWire.ReadLightingBrightness("razer_chroma_extended_matrix_get_brightness", Frame("030F84000A5A")) == 90,
            "lighting service brightness routes");
        Reject<InvalidDataException>(() => RazerChromaWire.ReadLightingBrightness("razer_chroma_standard_get_led_brightness",
            Frame("0203830102")), "missing brightness");
        Check(RazerChromaWire.RowLimit == 25 && RazerChromaWire.RowColors([new(1, 2, 3), new(4, 5, 6)]).SequenceEqual(colors) &&
            RazerChromaWire.Regional.Decode(2) == RazerHidLightingEffect.BreathingDual &&
            RazerChromaWire.Regional.Decode(8) == RazerHidLightingEffect.Custom && RazerChromaWire.Regional.Decode(7) is null,
            "soundbar RGB and restricted effect map");

        if (OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled) return;
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var mouse = catalog.Find(0x1532, 0x00CB)!;
        var connection = new RazerHidDeviceConnection(mouse, "qa-regions", "qa-regions", RazerHidEndpointState.Resolved,
            RazerHidDeviceService.GetCapabilities(mouse), RazerHidDeviceService.GetLightingZoneCapabilities(mouse), null);
        var transport = new ViewModels.RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(request => request[8] switch
        {
            0x80 => Frame("0F0F80000000000001000000000400000000", 2, request[2]),
            0x84 when request[10] == 4 => Frame("030F8401045A", 2, request[2]),
            0x84 => throw new RazerCommandRejectedException("Rejected brightness region."),
            0x04 when request[10] == 0 => Frame("030F04010050", 2, request[2]),
            _ => throw new InvalidOperationException("Unexpected brightness command."),
        });
        var service = new RazerHidDeviceService(catalog, transport);
        Check(service.GetBrightnessAsync(connection).GetAwaiter().GetResult() == 90 &&
            service.GetBrightnessAsync(connection).GetAwaiter().GetResult() == 90, "split-zone brightness");
        service.SetBrightnessAsync(connection, 80).GetAwaiter().GetResult();
        (byte, byte)[] expected = [(0x80, 0), (0x84, 1), (0x84, 4), (0x84, 4), (4, 0)];
        Check(transport.Requests.Select(r => (r[8], r[10])).SequenceEqual(expected),
            "only cache an accepted brightness read; writes still broadcast");
    }
}
#endif
