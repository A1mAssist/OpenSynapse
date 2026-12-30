#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Gamepad = OpenSynapse.Windows.Protocols.RazerGamepadProtocol;
using PadFunction = OpenSynapse.Windows.Protocols.RazerGamepadFunctionEncoder;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyGamepadWireData()
    {
        const byte tx = 0x1A, profile = 3, control = 2, button = 0x20;
        const RazerGamepadButtonMode shift = RazerGamepadButtonMode.Hypershift;
        var rgb = new RazerRgb(0x12, 0x34, 0x56);
        var zones = new RazerGamepadZones(0x2345, 0x6789, 0xABCD, true);
        var trigger = new RazerGamepadDigitalTrigger(0x12, true);
        var reports = new (byte[] Request, string TuplePayload)[]
        {
            (Gamepad.CreateGetBatteryLevelRequest(tx), "020780"),
            (Gamepad.CreateGetControlIdListRequest(tx), "500C80"),
            (Gamepad.CreateGetAnalogControlRequest(tx, profile, control, 6), "040C81030206"),
            (Gamepad.CreateGetSensitivityRequest(tx, profile, control), "030C820302"),
            (Gamepad.CreateSetSensitivityRequest(tx, profile, control, 0x34), "030C02030234"),
            (Gamepad.CreateGetZonesRequest(tx, profile, control), "090C850302"),
            (Gamepad.CreateSetZonesRequest(tx, profile, control, zones), "090C05030223456789ABCD01"),
            (Gamepad.CreateGetVibrationScaleRequest(tx, profile, 5), "030C860305"),
            (Gamepad.CreateSetVibrationScaleRequest(tx, profile, 5, 0x33), "030C06030533"),
            (Gamepad.CreateGetAdcMaskRequest(tx), "020C91"),
            (Gamepad.CreateSetAdcMaskRequest(tx, 0xFEED), "020C11FEED"),
            (Gamepad.CreateGetCircularityRequest(tx, profile, control), "030C920302"),
            (Gamepad.CreateSetCircularityRequest(tx, profile, control, RazerGamepadCircularity.Circular), "030C12030201"),
            (Gamepad.CreateGetTriggerRangeRequest(tx, profile, control), "040C930302"),
            (Gamepad.CreateSetTriggerRangeRequest(tx, profile, control, 0x12, 0x34), "040C1303021234"),
            (Gamepad.CreateGetTriggerModeRequest(tx, profile, control), "030C950302"),
            (Gamepad.CreateSetTriggerModeRequest(tx, profile, control, 1), "030C15030201"),
            (Gamepad.CreateGetDigitalTriggerRequest(tx, profile, control), "040C960302"),
            (Gamepad.CreateSetDigitalTriggerRequest(tx, profile, control, trigger), "040C1603021201"),
            (Gamepad.CreateGetIgnoreDPadDiagonalsRequest(tx, profile), "020C9703"),
            (Gamepad.CreateSetIgnoreDPadDiagonalsRequest(tx, profile, true), "020C170301"),
            (Gamepad.CreateGetRawInputRequest(tx), "500C98500C98"),
            (Gamepad.CreateGetCalibrationRequest(tx, RazerGamepadCalibrationControl.RightJoystick), "330C9902"),
            (Gamepad.CreateGetSocdRequest(tx, profile), "020C9B03"),
            (Gamepad.CreateSetSocdRequest(tx, profile, RazerGamepadSocdMode.AbsoluteUpPriority), "020C1B0304"),
            (Gamepad.CreateGetControllerModeSwitchRequest(tx, profile), "020C9C03"),
            (Gamepad.CreateSetControllerModeSwitchRequest(tx, profile, 2), "020C1C0302"),
            (Gamepad.CreateGetActiveProfileIdRequest(tx), "010584"),
            (Gamepad.CreateSetActiveProfileIdRequest(tx, profile), "01050403"),
            (Gamepad.CreateGetProfileIdListRequest(tx), "500581"),
            (Gamepad.CreateGetButtonIdListRequest(tx), "500284"),
            (Gamepad.CreateGetButtonAssignmentRequest(tx, profile, button, shift), "0A028C032001"),
            (Gamepad.CreateSetButtonAssignmentRequest(tx, profile, button, shift, RazerGamepadFunction.Controller, 1,
                [0x23, 0x12, 0x34, 0x56, 0x78]), "0A020C03200110012312345678"),
            (Gamepad.CreateGetProfilePollingRateRequest(tx, profile), "02008E03"),
            (Gamepad.CreateSetProfilePollingRateRequest(tx, profile, 0x0A), "02000E030A"),
            (Gamepad.CreateGetHighSpeedPollingRateRequest(tx, profile), "0200C003"),
            (Gamepad.CreateSetHighSpeedPollingRateRequest(tx, profile, 0x40), "0200400340"),
            (Gamepad.CreateGetDockExtendedFirmwareVersionRequest(tx), "040093"),
            (Gamepad.CreateGetChromaRegionIdListRequest(tx), "500F80"),
            (Gamepad.CreateGetChromaEffectIdListRequest(tx, 4), "500F8104"),
            (Gamepad.CreateGetChromaEffectRequest(tx, profile, 4), "500F820304"),
            (Gamepad.CreateSetChromaEffectRequest(tx, profile, 4, 2, 0x80, 5, [rgb]), "090F02030402800501123456"),
            (Gamepad.CreateSetChromaFrameRequest(tx, profile, 4, 7, 2, 3, [rgb, new(9, 8, 7)]), "0B0F030304070203123456090807"),
            (Gamepad.CreateGetChromaBrightnessRequest(tx, profile, 4), "030F840304"),
            (Gamepad.CreateSetChromaBrightnessRequest(tx, profile, 4, 0xD0), "030F040304D0"),
            (Gamepad.CreateGetInterhapticsModeRequest(tx), "001687"),
            (Gamepad.CreateSetInterhapticsModeRequest(tx, 7), "01160707"),
            (Gamepad.CreateGetInterhapticsIntensityRequest(tx), "0016A5"),
            (Gamepad.CreateSetInterhapticsIntensityRequest(tx, true, 50), "0216250132"),
        };
        foreach (var (request, tuplePayload) in reports)
            Check(request.SequenceEqual(Golden(tuplePayload)), $"request {tuplePayload}");

        var values = Enumerable.Range(0, 16).Select(index => (ushort)(0x1030 + index)).ToArray();
        foreach (var (selector, offset, hexValues) in new (byte, int, string)[]
        {
            (1, 10, "103010311032103310341035"), (2, 22, "1036103710381039103A103B"),
            (4, 34, "103C103D"), (8, 38, "103E103F"),
        })
        {
            var golden = Golden($"330C19{selector:X2}");
            Convert.FromHexString(hexValues).CopyTo(golden, offset);
            golden[89] = Checksum(golden);
            Check(Gamepad.CreateSetCalibrationRequest(tx, new(selector, values)).SequenceEqual(golden),
                $"isolated calibration block {selector}");
        }

        foreach (var pid in new ushort[] { 0x0A57, 0x0A74, 0x0A7C })
            Check(RazerGamepadService.ReportIdFor(pid) == 10, $"endpoint {pid:X4} report 10");
        foreach (var pid in new ushort[] { 0x0A45, 0x0A4C, 0x0A5A, 0x1013, 0x1025, 0x1030 })
            Check(RazerGamepadService.ReportIdFor(pid) == 4, $"endpoint {pid:X4} report 4");
        Check(Gamepad.ReadZones(Reply("030223456789ABCD80"), control, profile) == zones, "zones big-endian and nonzero bit");
        Check(Gamepad.ReadRawInput(Reply("010223454566678909AB0CCD")) == new RazerGamepadRawInput(0x0102, 0x2345, 0x4566, 0x6789, 0x09AB, 0x0CCD), "raw input fields");
        var calibration = Gamepad.ReadCalibration(Reply("041030103110321033103410351036103710381039103A103B103C103D103E103F"));
        Check(calibration.AnalogId == 4 && calibration.Values.SequenceEqual(values), "calibration read layout");
        var assignment = Gamepad.ReadButtonAssignment(Reply("03200110012312345678"), profile, button, shift);
        Check(assignment.DataSize == 1 && assignment.Data.SequenceEqual(new byte[] { 0x23, 0x12, 0x34, 0x56, 0x78 }), "assignment preserves padded data");
        foreach (var (encoded, hex) in new (RazerGamepadFunctionData, string)[]
        {
            (PadFunction.Off(), "00000000000000"),
            (PadFunction.Button(RazerGamepadButtonId.A), "01012000000000"),
            (PadFunction.Key(4, RazerGamepadModifiers.LeftAlt), "02020404000000"),
            (PadFunction.Key(230, RazerGamepadModifiers.LeftAlt, true, 2), "0D04400001F400"),
            (PadFunction.TurboButton(RazerGamepadButtonId.A), "0E0320008E0000"),
            (PadFunction.Macro(0xABCD, RazerGamepadMacroPlayback.Once, 5), "0303ABCD010000"),
            (PadFunction.Macro(0xABCD, RazerGamepadMacroPlayback.NTimes, 5), "0303ABCD050000"),
            (PadFunction.Macro(0xABCD, RazerGamepadMacroPlayback.ContinuousHeld), "0402ABCD000000"),
            (PadFunction.Macro(0xABCD, RazerGamepadMacroPlayback.ContinuousToggle), "0502ABCD000000"),
            (PadFunction.Macro(0xABCD, RazerGamepadMacroPlayback.Sequence), "0F02ABCD000000"),
            (PadFunction.Dpi(RazerGamepadDpiAction.Clutch, 0x1234, 0x5678), "06050512345678"),
            (PadFunction.Dpi(RazerGamepadDpiAction.Up, 12, 34), "06010100000000"),
            (PadFunction.Profile(RazerGamepadProfileAction.Specific, 4), "07020304000000"),
            (PadFunction.Profile(RazerGamepadProfileAction.Down, 4), "07010200000000"),
            (PadFunction.Multimedia(RazerGamepadMediaKey.CycleApps), "0A02029F000000"),
            (PadFunction.Power(RazerGamepadPowerKey.Sleep), "09018200000000"),
            (PadFunction.WindowsShortcut(RazerGamepadWindowsShortcut.XboxGameBar), "15016400000000"),
            (PadFunction.DoubleClick(), "0B010100000000"),
            (PadFunction.ModeButton(), "0C010100000000"),
            (PadFunction.Controller(RazerGamepadControllerButton.RightStickRight), "10018700000000"),
            (PadFunction.RazerKey(RazerGamepadRazerKey.HyperShift), "11015900000000"),
            (PadFunction.Scroll(RazerGamepadScrollAction.Up), "12010200000000"),
            (new((RazerGamepadFunction)0xFE, 1, [9, 8, 7, 6, 5]), "FE010908070605"),
        })
        {
            var request = Gamepad.CreateSetButtonAssignmentRequest(tx, profile, button, shift,
                encoded.Function, encoded.Size, encoded.Data);
            Check(request.SequenceEqual(Golden($"0A020C032001{hex}")), $"assignment write {hex}");
            var read = Gamepad.ReadButtonAssignment(Reply($"032001{hex}"), profile, button, shift);
            Check(read.Function == encoded.Function && read.DataSize == encoded.Size && read.Data.SequenceEqual(encoded.Data),
                $"assignment read {hex}");
        }
        Check(Gamepad.ReadControlIdList(Reply("020102FE")).SequenceEqual(new byte[] { 1, 2 }), "counted IDs skip padding");
        Check(Gamepad.ReadProfileIdList(Reply("00")).Count == 0, "empty counted IDs");
        Check(Gamepad.ReadChromaRegionList(Reply("0410100102")).Single() == new RazerGamepadChromaRegion(4, 16, 16, 1, 2), "region stride");
        Check(Gamepad.ReadChromaEffectIdList(Reply("040102")).SequenceEqual(new byte[] { 1, 2 }), "effect IDs after region");
        var effect = Gamepad.ReadChromaEffect(Reply("030402800501123456"));
        Check(effect.RegionId == 4 && effect.EffectId == 2 && effect.Flags == 0x80 && effect.Rate == 5 && effect.Colors.Single() == rgb, "effect fields");
        Check(Gamepad.ReadBatteryPercent(Reply("00FE")) == 99 && Gamepad.ReadBatteryPercent(Reply("00FF")) == 100, "battery scaling");
        Check(Gamepad.DecodeStandardPollingRate(0x03) == 333 && Gamepad.EncodeStandardPollingRate(100) == 0x0A, "standard polling codebook");
        Check(Gamepad.DecodeHighSpeedPollingRate(0x04) == 2000 && Gamepad.EncodeHighSpeedPollingRate(125) == 0x40, "high speed polling codebook");
        Check(Gamepad.ToVibrationScale(0xFF) == 100 && Gamepad.ToVibrationIndex(25) == 1, "vibration clamp and lower tie break");

        Reject(() => Gamepad.ReadZones(Reply("020223456789ABCD01"), control, profile), "wrong zone profile");
        Reject(() => Gamepad.ReadSensitivity(Reply("030134"), control, profile), "wrong control echo");
        Reject(() => Gamepad.ReadButtonAssignment(Reply("03200010012312345678"), profile, button, shift), "wrong mapping mode");
        Reject(() => Gamepad.ReadButtonAssignment(Reply("03200110062312345678"), profile, button, shift), "oversize mapping");
        Reject(() => Gamepad.ReadButtonIdList(Reply("030102")), "truncated ID list");
        Reject(() => Gamepad.ReadRawInput(Reply("0102030405060708090A0B")), "truncated raw input");
        Reject(() => Gamepad.ReadChromaEffect(Reply("030402800502123456")), "truncated colors");
        Reject(() => Gamepad.ReadChromaRegionList(Reply("04101001")), "truncated region");
        var oversized = Reply("030234");
        oversized[6] = 81;
        Reject(() => Gamepad.ReadSensitivity(oversized, control, profile), "oversize feature data");
        var echoRequest = Golden("030C820302");
        var echoReply = echoRequest.ToArray();
        echoReply[8] ^= 1;
        echoReply[89] = Checksum(echoReply);
        Check(!RazerFeatureReport.Matches(echoRequest, echoReply), "wrong command echo even with correct XOR");

        static byte[] Golden(string tuplePayload)
        {
            var frame = new byte[91];
            frame[0] = 4;
            frame[2] = tx;
            Convert.FromHexString(tuplePayload).CopyTo(frame, 6);
            frame[89] = Checksum(frame);
            return frame;
        }

        static byte[] Reply(string payload)
        {
            var data = Convert.FromHexString(payload);
            var frame = new byte[91];
            frame[6] = (byte)data.Length;
            data.CopyTo(frame, 9);
            return frame;
        }

        static byte Checksum(byte[] frame)
        {
            byte result = 0;
            foreach (var value in frame.AsSpan(3, 86)) result ^= value;
            return result;
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException($"Gamepad wire QA: {label}.");
        }

        static void Reject(Action action, string label)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException($"Gamepad wire QA accepted {label}.");
        }
    }
}
#endif
