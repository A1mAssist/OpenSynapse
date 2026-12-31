#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static void VerifyIndexedDpi()
    {
        var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00A6)!;
        var state = new RazerHidDpiStages(2, [new(1, 400, 450, 0xABCD), new(2, 800, 1000, 0x1234)]);
        var bytes = RazerHidMouseProtocol.SetDpiStages(device, state, 1).Report;
        Check(Convert.ToHexString(bytes, 6, 20) == "11040601020200019001C2ABCD01032003E81234", "indexed XY stage write");
        var raw = Convert.FromHexString("01090203019001C2ABCD09032003E81234");
        Check(RazerMousePrivateKeyRuntime.NextStage(raw, 82) == 3 && RazerMousePrivateKeyRuntime.NextStage(raw[..^1], 32) is null,
            "private key cycles by stage id, rejects a truncated table");
        Check(Enumerable.Range(0, 4).Select(i => RazerHidMappingActions.CreateAction(RazerHidMappingGroup.Dpi, i)!.Data.Single())
            .SequenceEqual(new byte[] { 1, 2, 6, 7 }), "stored DPI action order");
        Check(RazerMousePrivateKeyRuntime.DeviceModeProbes(0xFF).SequenceEqual(new (bool, byte)[]
            { (false, 255), (false, 0), (true, 255), (true, 0) }), "mode probe fallback order");
        var viper = ViperProduct184Protocol.CreateSetDpiStagesRequest(new(2, [new(1, 400, 450), new(2, 800, 1000)]));
        Check(Convert.ToHexString(viper, 6, 20) == "11040601020200019001C2000001032003E80000", "Viper stage write");
        Check(Convert.ToHexString(viper, 9, 17) == "01020200019001C2000001032003E80000",
            "Viper ignores read-only metadata when writing");
        bytes[1] = 2;
        bytes[8] = 0x86;
        foreach (byte first in new byte[] { 0, 1 })
        {
            bytes[12] = first;
            bytes[19] = (byte)(first + 1);
            bytes[6] = 38;
            bytes[89] = RazerFeatureReport.CalculateCrc(bytes);
            var read = RazerHidMouseProtocol.ParseDpiStages(device, bytes);
            Check(read.ActiveStage == 2 && read.Stages.SequenceEqual(state.Stages), "both numbering bases and Z metadata");
            Check(ViperDpiStagesProtocol.Parse(bytes).Stages[1] == new ViperDpiStage(2, 800, 1000), "Viper 38 byte reply");
        }
        foreach (var (offset, value) in new (int, byte)[] { (6, 16), (10, 3), (11, 6), (12, 2), (19, 3), (13, 0) })
        {
            var invalid = bytes.ToArray();
            invalid[offset] = value;
            if (offset == 13) invalid[14] = 1;
            invalid[89] = RazerFeatureReport.CalculateCrc(invalid);
            try { RazerHidMouseProtocol.ParseDpiStages(device, invalid); }
            catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException($"Invalid DPI stage byte accepted at {offset}");
        }
    }

    private static void VerifyFeatureFrames()
    {
        var request = RazerFeatureReport.CreateRequest(0x1F, 2, 7, 0x80, [1, 0xFE]);
        var expected = new byte[91];
        Convert.FromHexString("00001F00000002078001FE").CopyTo(expected, 0);
        expected[89] = 0x7A;
        Check(request.SequenceEqual(expected), "feature header, zero padding and XOR");
        expected[0] = 4;
        Check(RazerFeatureReport.CreateRequestFromRazerHidLogical(request.AsSpan(1), 4).SequenceEqual(expected),
            "logical HID request with gamepad report id");
        RazerFeatureReport.ValidatePreparedRequest(expected);
        expected[0] = 0;
        expected[1] = 2;
        Check(RazerFeatureReport.Matches(request, expected) && !RazerFeatureReport.Matches(request, expected.AsSpan(1)),
            "strict feature response length");
        expected[89] ^= 0x1F;
        Check(!RazerFeatureReport.Matches(request, expected) && RazerFeatureReport.MatchesWithTransactionChecksum(request, expected)
            && RazerFeatureReport.MatchesCommand(request, expected), "transaction XOR is route-specific");
        VerifyFeaturePayload();
        expected[89] = 0;
        Check(RazerFeatureReport.MatchesLeviathanResponse(request, expected) && !RazerFeatureReport.MatchesCommand(request, expected),
            "soundbar exception does not relax other routes");
        expected[89] = 0x7A;
        foreach (var i in new[] { 2, 3, 4, 7, 8 })
        {
            expected[i] ^= 1;
            if (i != 2) expected[89] ^= 1;
            Check(!RazerFeatureReport.Matches(request, expected) &&
                RazerFeatureReport.Matches(request, expected, true) == (i is 3 or 4) &&
                RazerFeatureReport.MatchesCommand(request, expected) == (i == 2), $"feature echo {i}");
            expected[i] ^= 1;
            if (i != 2) expected[89] ^= 1;
        }
        request[2] = 0xFF;
        Check(RazerFeatureReport.Matches(request, expected), "wildcard transaction");
        var full = new byte[80];
        full[^1] = 0x55;
        Check(RazerFeatureReport.CreateRequestWithDeclaredSize(0, 1, 0, 0, full)[89] == 0x54,
            "checksum includes last byte beyond declared size");
        try { RazerFeatureReport.CreateRequest(0, 1, 0, 0, full); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Unexpected overlong standard request");
    }

    private static void VerifyFeaturePayload()
    {
        var frame = RazerFeatureReport.CreateRequestWithDeclaredSize(0x1F, 1, 0, 0x85, [0, 4]);
        frame[1] = 1;
        Check(RazerHidStandardProtocol.Arguments(frame, 1).SequenceEqual(new byte[] { 0 }) &&
            RazerHidStandardProtocol.RawArguments(frame) is { Length: 80 } raw && raw[1] == 4,
            "declared and full-capacity payload views");
        frame[1] = 2;
        frame[89] ^= 0x1F;
        Check(RazerHidStandardProtocol.Arguments(frame, 1).Length == 1, "transaction-inclusive payload XOR");
        Reject(frame[..^1], 1);
        Reject(frame, 2);
        foreach (var (offset, value) in new (int, byte)[] { (1, 3), (6, 81), (89, 0) })
        {
            var invalid = frame.ToArray();
            invalid[offset] = value;
            if (offset == 6) invalid[89] = RazerFeatureReport.CalculateCrc(invalid);
            Reject(invalid, 1);
        }

        static void Reject(byte[] invalid, byte minimum)
        {
            try { RazerHidStandardProtocol.Arguments(invalid, minimum); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid feature payload accepted");
        }
    }

    private static void VerifyScalarDpi()
    {
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var byteDevice = catalog.Find(0x1532, 0x0015)!;
        var frame = RazerHidMouseProtocol.SetDpi(byteDevice, 1600, 800).Report;
        Check(Convert.ToHexString(frame, 6, 6) == "0304013C1E00", "legacy-byte DPI write scale");
        var modern = catalog.Find(0x1532, 0x0025)!;
        frame = RazerHidMouseProtocol.SetDpi(modern, 1600, 800, 1).Report;
        Check(Convert.ToHexString(frame, 6, 10) == "07040501064003200000", "u16 DPI write offsets and storage");

        var response = RazerFeatureReport.CreateRequest(0x1F, 5, 4, 0x85, [0, 6, 64, 3, 32]);
        response[1] = 2;
        Check(RazerHidMouseProtocol.ParseDpi(response, false) == (1600, 800), "u16 DPI response layout");
        response = RazerFeatureReport.CreateRequest(0x1F, 2, 4, 0x81, [60, 120]);
        response[1] = 2;
        Check(RazerHidMouseProtocol.ParseDpi(response, true) == (1588, 3176), "byte DPI response scale");
        response = RazerFeatureReport.CreateRequest(0x1F, 2, 4, 0x81, [4, 44]);
        response[1] = 2;
        Check(RazerHidStandardProtocol.ParseP1Dpi(response) == (200, 1200), "P1 DPI scale");
    }

    private static void VerifyStandardHidCommands()
    {
        const string firmware = "razer_chroma_standard_get_firmware_version";
        const string serial = "razer_chroma_standard_get_serial";
        const string mode = "razer_chroma_standard_get_device_mode";
        const string setMode = "razer_chroma_standard_set_device_mode";
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var legacy = catalog.Devices.Where(d => d.UsesLegacyInfo).ToArray();
        Check(legacy.Length == 24 && legacy.Count(d => d.UsesP1DpiScale) == 12 &&
            catalog.Find(0x1532, 0x0206) is null && catalog.Find(0x1532, 0x0900) is null,
            "P1 read-only probe inventory");
        foreach (var probe in legacy)
        {
            var infoOnly = probe.ProductId is 0x0116 or 0x011D;
            var mouse = probe.UsesP1DpiScale;
            Check(probe.Transactions.Count == (infoOnly ? 1 : mouse ? 6 : 3) &&
                probe.Transactions.All(t => t.Key.Contains("_get_", StringComparison.Ordinal) && t.Value == 0xFF) &&
                probe.SourceCapabilities.All(c => c.StartsWith("get_", StringComparison.Ordinal)) &&
                probe.PollingRates.Count == 0 && probe.CommandSequences.Count == 0 &&
                probe.DeviceWait.TotalMilliseconds == 5, $"P1 probe admission {probe.ProductId:X4}");
            if (infoOnly)
            {
                Check(probe.SourceCapabilities.SetEquals(["get_firmware"]) && probe.BuilderArgumentPrefixes.Count == 0,
                    "Blade firmware only");
                Verify(RazerHidStandardProtocol.GetFirmware(probe), firmware, "04008700000000", 0xFF);
                continue;
            }
            Check(Convert.ToHexString(probe.BuilderArgumentPrefixes["razer_chroma_standard_get_led_brightness"].Single().Span)
                == (mouse ? "01" : "0105"), "P1 brightness prefix");
            if (probe.ProductId is 0x0021 or 0x0031 or 0x0033)
                CheckProbe(probe.ProductId, "04009300000000", "0200910000", "160092");
            else CheckProbe(probe.ProductId, "04008700000000", "0200810000", "160082");
        }
        Check(catalog.Find(0x1532, 0x0033)!.MaximumDpi == 8200 && catalog.Find(0x1532, 0x0007)!.MaximumDpi is null,
            "known and unknown P1 DPI limits");
        CheckProbe(0x00A6, "0200810000", "0200870000", "160082");
        CheckProbe(0x00C4, "0200810000", "04008700000000", "160082");
        Check(RazerHidDeviceCatalog.UsesExtendedFirmwareVersion(0x00C5) &&
            !RazerHidDeviceCatalog.UsesExtendedFirmwareVersion(0x00C1) &&
            RazerHidStandardProtocol.UsesProtocol25DeviceMode(catalog.Find(0x1532, 0x00BE)!) &&
            RazerHidStandardProtocol.UsesProtocol25DeviceMode(catalog.Find(0x1532, 0x00BF)!) &&
            !RazerHidStandardProtocol.UsesProtocol25DeviceMode(catalog.Find(0x1532, 0x00AB)!),
            "extended firmware is model-specific, mode commands are link-specific");

        var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00A6)!;
        var transactions = new Dictionary<string, byte> { [mode] = 0x42, [setMode] = 0x42 };
        device = device.WithCapabilitiesAndTransactions(device.SourceCapabilities, transactions);
        Verify(RazerHidStandardProtocol.GetEditionInformation(device), mode, "030086000000");
        Verify(RazerHidStandardProtocol.GetDeviceMode(device, false), setMode, "0200840000");
        Verify(RazerHidStandardProtocol.GetDeviceMode(device, true), setMode, "000182");
        Verify(RazerHidStandardProtocol.SetDeviceMode(device, 3, false, 5), setMode, "0200040305");
        Verify(RazerHidStandardProtocol.SetDeviceMode(device, 3, true, 5), setMode, "0201020305");
        Verify(RazerHidStandardProtocol.GetDeviceMode(0x42, true), mode, "000182");
        Verify(RazerHidStandardProtocol.SetDeviceMode(0x42, 3, true), setMode, "0201020300");
        Check(BladeDeviceModeProtocol.CreateSetSoftwareRequest(0x42).SequenceEqual(
            RazerHidStandardProtocol.SetDeviceMode(0x42, 3, false).Report), "Blade shares the standard mode command");

        foreach (var name in new[] { "get_led_state", "set_led_state", "get_led_effect", "set_led_effect",
            "get_led_rgb", "set_led_rgb", "set_led_blinking", "get_led_brightness", "set_led_brightness" })
            transactions.Add("razer_chroma_standard_" + name, 0x42);
        VerifyLed(RazerHidStandardProtocol.GetLedState(device, 1, 5), "get_led_state", "030380010500");
        VerifyLed(RazerHidStandardProtocol.SetLedState(device, 1, 5, true), "set_led_state", "030300010501");
        VerifyLed(RazerHidStandardProtocol.GetLedEffect(device, 1, 5), "get_led_effect", "030382010500");
        VerifyLed(RazerHidStandardProtocol.SetLedEffect(device, 1, 5, RazerHidClassicLedEffect.Spectrum), "set_led_effect", "030302010504");
        VerifyLed(RazerHidStandardProtocol.GetLedColor(device, 1, 5), "get_led_rgb", "0503810105000000");
        VerifyLed(RazerHidStandardProtocol.SetLedColor(device, 1, 5, new(11, 22, 33)), "set_led_rgb", "05030101050B1621");
        VerifyLed(RazerHidStandardProtocol.SetLedBlinking(device, 1, 5), "set_led_blinking", "04030401050505");
        VerifyLed(RazerHidStandardProtocol.GetLedBrightness(device, 1, 5), "get_led_brightness", "030383010500");
        VerifyLed(RazerHidStandardProtocol.SetLedBrightness(device, 1, 5, 0x90), "set_led_brightness", "030303010590");
        transactions.Remove("razer_chroma_standard_set_led_brightness");
        try { RazerHidStandardProtocol.SetLedBrightness(device, 1, 5, 0x90); }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Data-driven command bypassed device admission");

        static void CheckProbe(ushort pid, string primary, string fallback, string serialBytes)
        {
            var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!;
            Verify(RazerHidStandardProtocol.GetFirmware(device), firmware, primary, device.GetRequiredTransaction(firmware));
            Verify(RazerHidStandardProtocol.GetFirmwareFallback(device), firmware, fallback, device.GetRequiredTransaction(firmware));
            Verify(RazerHidStandardProtocol.GetSerial(device), serial, serialBytes, device.GetRequiredTransaction(serial));
        }

        static void VerifyLed(RazerHidRequest request, string name, string wire) =>
            Verify(request, "razer_chroma_standard_" + name, wire);

        static void Verify(RazerHidRequest request, string builder, string wire, byte transaction = 0x42)
        {
            var expected = new byte[91];
            expected[2] = transaction;
            var command = Convert.FromHexString(wire);
            command.CopyTo(expected, 6);
            foreach (var value in command) expected[89] ^= value;
            Check(request.BuilderName == builder && request.Report.SequenceEqual(expected), $"standard wire: {builder} {wire}");
        }
    }

    private static void VerifyMappingWireData()
    {
        Wire(RazerHidMappingProtocol.GetButtonList(), "getButtonList", "500284");
        Wire(RazerHidMappingProtocol.GetKeyAssignmentList(2, 1), "getKeyAssignmentList", "50028F020100");
        Wire(RazerHidMappingProtocol.GetAssignment(2, 4, 1), "getAssignment", "0A028C020401");
        Wire(RazerHidMappingProtocol.GetKeyAssignment(2, 4, 1, 12), "getKeyAssignment", "0C028D020401");
        Wire(RazerHidMappingProtocol.SetAssignment(2, 4, 1, 7, [3]), "setAssignment", "0A020C020401070103");
        Wire(RazerHidMappingProtocol.SetKeyAssignment(2, 4, 1, 7, [3], 12), "setKeyAssignment", "0C020D020401070103");
        Wire(RazerHidMappingProtocol.GetAnalogKeyAssignment(2, 4, 1), "getAnalogKeyAssignment", "0A0292020401");
        Wire(RazerHidMappingProtocol.SetAnalogKeyAssignment(2, 4, 1, 17, 18, 7, [1, 2, 3, 4, 5]),
            "setAnalogKeyAssignment", "0C0212020401111207050102030405");
        Wire(RazerHidMappingProtocol.GetActiveKeymap(2), "getActiveKeymap", "0202B60200");
        Wire(RazerHidMappingProtocol.GetObmKeymap(), "getObmKeymap", "0102B7");
        Wire(RazerHidMappingProtocol.SetObmKeymap(3), "setObmKeymap", "01023703");
        Wire(RazerHidMappingProtocol.GetMultiKeyAssignment(2, 4, 1), "getMultiKeyAssignment", "0A029E020401");
        Wire(RazerHidMappingProtocol.GetMultiKeyAssignments(2, [4, 5], 1), "getMultiKeyAssignments",
            "13029E020401000000000000000501");
        var analogRead = RazerAnalogKeyProtocol.CreateGetMultiKeyAssignmentRequest(0x42, 2, [new(4, (RazerButtonAssignmentMode)1)]);
        Check(analogRead.SequenceEqual(Expected("0A029E020401", 0x42)), "analog bulk read retains caller transaction");
        var analogWrite = RazerAnalogKeyProtocol.CreateSetMultiKeyAssignmentRequest(0x42, 2,
            [new(4, (RazerButtonAssignmentMode)1, (RazerButtonFunctionType)7, 1, new byte[] { 3, 5 })]);
        Check(analogWrite.SequenceEqual(Expected("0A021E02040107010305", 0x42)), "analog bulk preserves declared and physical action widths");

        var reply = Reply("13029E0204010701030000000005010502040A000000");
        var batch = RazerHidMappingProtocol.ParseMultiKeyAssignments(reply, [4, 6], 1);
        Check(batch.Count == 1 && batch[4].Data.SequenceEqual(new byte[] { 3 }), "omitted keys remain available to single-read fallback");
        var bulk = RazerAnalogKeyProtocol.ParseMultiKeyAssignments(reply);
        Check(bulk.Entries.Count == 2 && bulk.Entries[1].Data.Count == 5, "analog bulk returns physical action widths");
        var key = RazerHidMappingProtocol.ParseAssignment(Reply("07028C020401" + $"{RazerHidMappingFunctions.KeyCode:X2}01030A"));
        Check(key.Data.SequenceEqual(new byte[] { 3, 10 }), "size-one keyboard action uses its full width");
        var disabled = RazerHidMappingProtocol.ParseAssignment(Reply("07028C020401" + $"{RazerHidMappingFunctions.Off:X2}020000"));
        Check(disabled.Data.Count == 0, "zero-padded Off is canonical");
        Check(RazerHidMappingProtocol.ParseAssignment(Reply("07028C0204010A0100E2")).Data is [0, 0xE2] &&
            RazerHidMappingProtocol.ParseAssignment(Reply("07028D0204010A0100E2")).Data is [0],
            "only the button table extends a one-byte media usage");
        Check(RazerHidMappingProtocol.ParseAssignment(Reply("06028C0204010C0100")).Data is [1] &&
            RazerHidMappingProtocol.ParseAssignment(Reply("06028D0204010C0100")).Data is [0] &&
            RazerHidMappingProtocol.PrepareAssignmentData(false, RazerHidMappingFunctions.MediaKeys, [0]) is [0],
            "button echo repair and mouse snapshot guards leave keyboard data intact");
        var analog = RazerHidMappingProtocol.ParseAnalogAssignment(Reply("0802920204011112070103"));
        Check(analog.ThresholdL == 17 && analog.ThresholdH == 18 && analog.Data.SequenceEqual(new byte[] { 3 }), "analog threshold roundtrip");
        try { RazerHidMappingProtocol.ParseAnalogAssignment(Reply("0802920204011112070203")); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Truncated analog assignment accepted");

        static byte[] Reply(string wire)
        {
            var report = Expected(wire);
            report[1] = 2;
            return report;
        }

        static byte[] Expected(string wire, byte transaction = 0x1F)
        {
            var report = new byte[91];
            report[2] = transaction;
            var bytes = Convert.FromHexString(wire);
            bytes.CopyTo(report, 6);
            foreach (var item in bytes) report[89] ^= item;
            return report;
        }

        static void Wire(RazerHidRequest request, string name, string wire) =>
            Check(request.BuilderName == "mapping." + name && request.Report.SequenceEqual(Expected(wire)), $"mapping wire: {name}");
    }

    private sealed class StaleFeatureIo : IHidFeatureChannel
    {
        public int Sends, Reads;
        public byte[] Reply = [];
        public void Send(byte[] report) { Sends++; Reply[2] = report[2]; }
        public byte[] Read() => ++Reads == 1 ? new byte[64] : Reply;
        public void Dispose() { }
    }

    private static async Task VerifyProtocol40WireDataAsync()
    {
        Wire(RazerProtocol40HeadsetProtocol.CreateConnect(), "020060000000000087");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetBattery(), "020060000000000780");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetCharging(), "020060000000020784");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetEqPreset(), "0200600000000218800001");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetEqBands(), "0200600000000218810001");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetMicMute(), "0200600000000318840002");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetSidetone(), "0200600000000318840003");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetDnd(), "02006000000001188501");
        Wire(RazerProtocol40HeadsetProtocol.CreateSetDnd(true), "0200600000000218050101");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetAudioGestureControl(), "0200600000000218A201");
        Wire(RazerProtocol40HeadsetProtocol.CreateSetAudioGestureControl(true), "0200600000000218220101");
        Wire(RazerProtocol40HeadsetProtocol.CreateGetTapSpeed(), "0200600000000218A701");
        Wire(RazerProtocol40HeadsetProtocol.CreateSetTapSpeed(120), "02006000000004182701010078");
        Wire(RazerMxicHeadsetProtocol.CreateGetEqBandsClass18(), "0200600000000C18810001");
        Wire(RazerMxicHeadsetProtocol.CreateSetEqPresetClass18(3), "02006000000004180000010003");
        Wire(RazerMxicHeadsetProtocol.CreateSetEqBandsClass18([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]),
            "0200600000000C180100010102030405060708090A");
        Wire(RazerMxicHeadsetProtocol.CreateGetMicMuteClass18(), "0200600000000218840102");
        Wire(RazerMxicHeadsetProtocol.CreateSetMicMuteClass18(true), "020060000000031804010201");
        Wire(RazerMxicHeadsetProtocol.CreateSetAudioDnd(0x059F, true), "0200600000000218050001");
        Wire(RazerProtocol40HeadsetProtocol.CreateChromaConnect(), "020001000000000087");
        Wire(RazerProtocol40HeadsetProtocol.CreateSetChromaBrightness(50), "020001000000030F0400007F");
        Wire(RazerProtocol40HeadsetProtocol.CreateSetChromaEffect(1, 9, [10, 20, 30]), "020001000900090F020000010009010A141E");
        var colors = Enumerable.Range(1, 45).Select(value => (byte)value).ToArray();
        Wire(RazerProtocol40HeadsetProtocol.CreateSetChromaEffect(1, 9, colors),
            "020001003300330F0200000100090F" + Convert.ToHexString(colors));

        Wire(RazerProtocol40HeadsetProtocol.CreateSetChromaBrightness(200), "020001000000030F040000FF");
        Check(RazerProtocol40HeadsetProtocol.TapSpeeds.SequenceEqual(new ushort[] { 30, 60, 90, 120 }) &&
            !RazerProtocol40HeadsetProtocol.IsValidTapSpeed(31), "declared touch speeds");
        foreach (var speed in RazerProtocol40HeadsetProtocol.TapSpeeds)
            Check(RazerProtocol40HeadsetProtocol.ReadTapSpeed(RazerProtocol40HeadsetProtocol.CreateSetTapSpeed(speed).AsSpan(9)) == speed,
                "touch speed request and readback");
        Reject<ArgumentOutOfRangeException>(() => RazerProtocol40HeadsetProtocol.CreateSetTapSpeed(31), "milliseconds");
        // The six-byte effect prefix plus 16 colours would overwrite the checksum at byte 62.
        foreach (var length in new[] { 2, 48, 51 })
            Reject<ArgumentException>(() => RazerProtocol40HeadsetProtocol.CreateSetChromaEffect(1, 9, new byte[length]), "rgb");

        static void Reject<T>(Action action, string parameter) where T : ArgumentException
        {
            try { action(); }
            catch (T error) when (error.GetType() == typeof(T) && error.ParamName == parameter) { return; }
            throw new InvalidOperationException($"Invalid protocol40 {parameter} accepted");
        }

        var request = RazerProtocol40HeadsetProtocol.CreateGetBattery();
        byte[] response = [.. Expected("020260000000020780FF3E"), 0xCC, 0xDD];
        Check(RazerProtocol40HeadsetProtocol.TryReadValue(response, request, out var value) &&
            RazerProtocol40HeadsetProtocol.ReadBatteryPercent(value) == 62, "protocol40 battery and padded reply");
        foreach (var (offset, mutation) in new (int, byte)[] { (0, 1), (1, 1), (2, 1), (5, 1), (6, 0x40), (7, 1), (8, 1), (62, 1) })
        {
            var invalid = response.ToArray();
            invalid[offset] ^= mutation;
            if (offset is >= 3 and < 62) invalid[62] ^= mutation;
            Check(!RazerProtocol40HeadsetProtocol.TryReadValue(invalid, request, out _), $"protocol40 rejects reply at {offset}");
        }
        Check(!RazerProtocol40HeadsetProtocol.TryReadValue(response.AsSpan(0, 63), request, out _) &&
            RazerProtocol40HeadsetProtocol.ReadTapSpeed([1, 1, 0, 90]) == 90, "protocol40 short frame and tap speed");

        var io = new StaleFeatureIo { Reply = response.ToArray() };
        await using var channel = new HidFeatureSession(RazerMxicWire.For(0x05B9).Feature!, io);
        var result = await channel.QueryAsync(request, [0xFF], default);
        Check(result is [62] && io is { Sends: 1, Reads: 2 }, "stale feature: poll without resending");
        try
        {
            await channel.QueryAsync(request, [0xFE], default);
            throw new InvalidOperationException("accepted mismatched selector");
        }
        catch (InvalidDataException) { Check(io is { Sends: 2, Reads: 3 }, "terminal selector error must stop polling"); }

        await channel.SendAsync(RazerProtocol40HeadsetProtocol.CreateConnect(), default);
        Check(io is { Sends: 3, Reads: 3 }, "protocol40 does not poll after send");
        io.Reply = new byte[64];
        Check(await channel.QueryAsync(request, [], default) is null && io is { Sends: 4, Reads: 9 },
            "optional reply exhausts six polls without resending");
        await VerifyFeatureSessionLifetimeAsync();
        if (!OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled)
            await VerifyLightingAsync();

        static async Task VerifyLightingAsync()
        {
            var reports = new List<byte[]>();
            var service = new RazerHidSpecialLightingService(
                (_, _, _) => throw new InvalidOperationException("Expected Feature, not Output"),
                (_, report, _) => { reports.Add(report.ToArray()); return Task.CompletedTask; });
            var effects = new (RazerHidLightingEffect Effect, string Wire)[]
            {
                (RazerHidLightingEffect.Off, "020001000600060F02000000000000"),
                (RazerHidLightingEffect.Static, "020001000900090F020000010000010A141E"),
                (RazerHidLightingEffect.BreathingSingle, "020001000900090F020000020000010A141E"),
                (RazerHidLightingEffect.Spectrum, "020001000600060F02000003000000"),
            };
            var connection = new RazerHidSpecialLightingConnection(0x05B9, "QA", RazerHidSpecialLightingKind.Protocol40Chroma,
                "qa", "qa", null, null, effects.Select(item => item.Effect).ToHashSet(), true, true, null);
            foreach (var (effect, _) in effects)
                await service.SetKrakenLightingAsync(connection, new(effect, Primary: new(10, 20, 30)), brightness: 50);
            Check(reports.Count == 2 + effects.Length, "protocol40 sends one handshake, one brightness and one frame per effect");
            Wire(reports[0], "020001000000000087");
            Wire(reports[1], "020001000000030F0400007F");
            for (var i = 0; i < effects.Length; i++) Wire(reports[i + 2], effects[i].Wire);
            reports.Clear();
            try
            {
                await service.SetKrakenLightingAsync(connection, new(RazerHidLightingEffect.Custom), brightness: 100);
                throw new InvalidOperationException("Accepted a custom protocol40 frame");
            }
            catch (NotSupportedException) { Check(reports.Count == 0, "unsupported effect must not write brightness"); }
        }

        static byte[] Expected(string wire)
        {
            var frame = new byte[64];
            Convert.FromHexString(wire).CopyTo(frame, 0);
            foreach (var item in frame.AsSpan(3, 59)) frame[62] ^= item;
            return frame;
        }

        static void Wire(byte[] report, string wire) => Check(report.SequenceEqual(Expected(wire)), $"protocol40 wire: {wire}");
    }
}
#endif
