#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using AnalogKeys = OpenSynapse.Windows.Protocols.RazerAnalogKeyProtocol;
using AnalogStick = OpenSynapse.Windows.Protocols.RazerAnalogJoystickProtocol;
using DepthInput = OpenSynapse.Windows.Devices.RazerAnalogDepthReport;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyAnalogWireData()
    {
        const byte tx = 0x4B, profile = 3, key = 0x1F, other = 0x21;
        const RazerDynamicKeystrokeInterruptMode dedicated = RazerDynamicKeystrokeInterruptMode.Dedicated;
        var actuation = new RazerAnalogActuationPoint(key, 0xABCD, 0x1234);
        var trigger = new RazerAnalogRapidTrigger(key, true, 0x2345, 0x6789);
        var modTap = new RazerAnalogModTapAssignment(key, true, 4, 0xA0);
        var snap = new RazerAnalogSnapTapPair(key, other, 4);
        foreach (var (report, encoded) in new (byte[], string)[]
        {
            (AnalogKeys.CreateGetMultiAnalogKeyActuationPointRequest(tx, 1, profile, [key, other]), "0C029901031F0000000021"),
            (AnalogKeys.CreateSetMultiAnalogKeyActuationPointRequest(tx, 1, profile, [actuation]), "07021901031FABCD1234"),
            (AnalogKeys.CreateGetMultiAnalogKeyRapidTriggerRequest(tx, 1, profile, [key, other]), "0E029A01031F000000000021"),
            (AnalogKeys.CreateSetMultiAnalogKeyRapidTriggerRequest(tx, 1, profile, [trigger]), "08021A01031F0123456789"),
            (AnalogKeys.CreateGetMultiModTapKeyAssignmentRequest(tx, profile, [key, other]), "09029B031F00000021"),
            (AnalogKeys.CreateSetMultiModTapKeyAssignmentRequest(tx, profile, [modTap]), "05021B031F0104A0"),
            (AnalogKeys.CreateGetAnalogKeyContinuousRapidTriggerRequest(tx, profile), "0202A003"),
            (AnalogKeys.CreateSetAnalogKeyContinuousRapidTriggerRequest(tx, profile, true), "0202200301"),
            (AnalogKeys.CreateGetAnalogKeyBottomDeadZoneRequest(tx, profile), "0202A803"),
            (AnalogKeys.CreateSetAnalogKeyBottomDeadZoneRequest(tx, profile, 8), "0202280308"),
            (AnalogKeys.CreateGetAnalogReportModeRequest(tx), "0102AA"),
            (AnalogKeys.CreateSetAnalogReportModeRequest(tx, 1), "01022A01"),
            (AnalogKeys.CreateGetKeyboardKillSwitchRequest(tx, profile), "0402A103"),
            (AnalogKeys.CreateSetKeyboardKillSwitchRequest(tx, profile, true, key, other), "04022103011F21"),
            (AnalogKeys.CreateGetAnalogSnapTapRequest(tx, profile), "0F02A703"),
            (AnalogKeys.CreateSetAnalogSnapTapRequest(tx, profile, true, [snap, new(18, 32, 1)]), "0F02270302011F2104122001"),
            (AnalogKeys.CreateGetDynamicKeystrokeInterruptsRequest(tx, profile), "0702AE03"),
            (AnalogKeys.CreateSetDynamicKeystrokeInterruptsRequest(tx, profile, true, dedicated, [key, other]), "07022E0301011F21"),
            (AnalogStick.CreateGetReportModeRequest(tx), "0102B8"),
            (AnalogStick.CreateSetReportModeRequest(tx, 1), "01023801"),
            (AnalogStick.CreateGetMappingModeRequest(tx, profile), "0202B903"),
            (AnalogStick.CreateSetMappingModeRequest(tx, profile, 1), "0202390301"),
        }) Check(report.SequenceEqual(Frame(encoded, 0)), $"request {encoded}");

        var points = AnalogKeys.ParseMultiAnalogKeyActuationPoints(Frame("0C029901031FABCD1234210001FFFF"));
        Check(points.DataType == 1 && points.ClassId == profile && points.Points.Count == 2 &&
              points.Points[0] == actuation && points.Points[1] == new RazerAnalogActuationPoint(other, 1, 65535), "actuation stride and byte order");
        var triggers = AnalogKeys.ParseMultiAnalogKeyRapidTriggers(Frame("08029A01031F8023456789"));
        Check(triggers.DataType == 1 && triggers.ClassId == profile && triggers.Entries.Single() == trigger, "rapid trigger");
        Check(AnalogKeys.ParseMultiModTapKeyAssignments(Frame("05029B031F0104A0")).Entries.Single() == modTap, "Mod Tap");
        Check(AnalogKeys.ParseAnalogKeyContinuousRapidTrigger(Frame("0202A00301")) == new RazerAnalogKeyContinuousRapidTrigger(profile, true), "continuous");
        Check(AnalogKeys.ParseAnalogKeyBottomDeadZone(Frame("0202A80308")) == new RazerAnalogKeyBottomDeadZone(profile, 8), "bottom dead zone");
        Check(AnalogKeys.ParseAnalogReportMode(Frame("0102AA01")) == 1, "report mode");
        Check(AnalogKeys.ParseKeyboardKillSwitch(Frame("0402A103011F21")) == new RazerAnalogKeyKillSwitch(profile, true, key, other), "legacy kill switch");
        var state = AnalogKeys.ParseAnalogSnapTap(Frame("0602A70301011F2104"));
        AnalogKeys.ValidateSnapTapReply(null, profile, state);
        Check(state.Enabled && state.Pairs.Single() == snap, "short Snap Tap");
        var keys = AnalogKeys.ParseDynamicKeystrokeInterrupts(Frame("0602AE0301011F0021"));
        Check(keys.ClassId == profile && keys.Enabled && keys.Mode == dedicated && keys.KeyIds.SequenceEqual(new[] { key, other }), "interrupt zero padding");
        Check(AnalogStick.ParseReportMode(Frame("0102B801")) == 1 &&
              AnalogStick.ParseMappingMode(Frame("0202B90302")) == new RazerAnalogJoystickMappingMode(profile, 2), "joystick modes");
        Check(AnalogStick.DefaultJoystickKeyIds.SequenceEqual(Convert.FromHexString("121F20211113141A15233D2C3A3C1002030405")) &&
              !AnalogStick.GetJoystickKeyIds(0x02A6, false).Contains((byte)39) && AnalogStick.GetJoystickKeyIds(0x02A6, true).Last() == 39 &&
              !AnalogStick.GetJoystickKeyIds(0x02A7, true).Contains((byte)39), "joystick extra key requires verified readback");
        Check(AnalogKeys.MaxActuationPointsFor(0x02A7) == 5 && AnalogKeys.MaxRapidTriggerKeysFor(0x02A7) == 5 &&
            AnalogKeys.MaxActuationPointsFor(0x02A6) == 15 && AnalogKeys.MaxRapidTriggerKeysFor(0x02A6) == 13 &&
            AnalogKeys.MaxModTapAssignments == 19 && AnalogKeys.MaxDynamicKeystrokeInterruptKeys == 4 && AnalogKeys.MaxSnapTapPairs == 4,
            "read limits");
        Check(AnalogKeys.CreateSetMultiAnalogKeyActuationPointRequest(tx, 0, profile, new RazerAnalogActuationPoint[15])[6] == 77 &&
              AnalogKeys.CreateSetMultiAnalogKeyRapidTriggerRequest(tx, 0, profile, new RazerAnalogRapidTrigger[13])[6] == 80,
              "full-size writes");
        Check(AnalogKeys.ToThreshold(0) == 1638 && AnalogKeys.ToThreshold(5) == 65520 && AnalogKeys.ToMillimeters(16380) == 1 &&
              AnalogKeys.ToBottomDeadZone(0.25) == 3 && AnalogKeys.BottomDeadZoneMillimeters(8) == 0.8, "switch units");
        Reject<ArgumentOutOfRangeException>(() => AnalogKeys.CreateGetMultiModTapKeyAssignmentRequest(tx, profile, new byte[20]), "Mod Tap overflow");
        Reject<InvalidDataException>(() => AnalogKeys.ParseMultiAnalogKeyActuationPoints(Frame("06029901031FABCD12")), "partial actuation");
        Reject<InvalidDataException>(() => AnalogKeys.ParseMultiAnalogKeyRapidTriggers(Frame("07029A01031F01234567")), "partial trigger");
        Reject<InvalidDataException>(() => AnalogKeys.ParseMultiModTapKeyAssignments(Frame("04029B031F0104")), "partial Mod Tap");
        Reject<InvalidDataException>(() => AnalogKeys.ParseAnalogSnapTap(Frame("0602A70302011F2104")), "truncated pairs");
        Reject<InvalidDataException>(() => AnalogKeys.ValidateSnapTapReply(null, 4, state), "wrong profile");
        Reject<ArgumentException>(() => AnalogKeys.ValidateSnapTap(null, true, [snap, new(18, other, 0)]), "duplicate keys");
        Reject<NotSupportedException>(() => AnalogKeys.ValidateSnapTap(null, true, [snap], legacy: true), "legacy mode");
        Reject<InvalidDataException>(() => AnalogKeys.ParseDynamicKeystrokeInterrupts(Frame("0302AE030102")), "unknown interrupt mode");
        Reject<InvalidDataException>(() => AnalogKeys.ParseDynamicKeystrokeInterrupts(Frame("0802AE030101")), "interrupt length");
        var invalid = Frame("0102B801");
        invalid[89] ^= 1;
        Reject<InvalidDataException>(() => AnalogStick.ParseReportMode(invalid), "bad joystick XOR");

        var snapshot = new byte[47];
        Convert.FromHexString("0B021FABCD210102").CopyTo(snapshot, 0);
        var samples = DepthInput.Parse(snapshot);
        Check(samples.Count == 2 && samples[0] == new RazerAnalogDepthSample(key, 0xABCD) &&
              samples[1] == new RazerAnalogDepthSample(other, 0x0102) && DepthInput.MaximumEntries == 15, "depth snapshot");
        snapshot[^1] = 1;
        Reject<InvalidDataException>(() => DepthInput.Parse(snapshot), "nonzero depth padding");
        snapshot[^1] = 0;
        snapshot[5] = key;
        Reject<InvalidDataException>(() => DepthInput.Parse(snapshot), "duplicate depth key");
        Check(DepthInput.AnalogV1MinimumInputLength == 4 && DepthInput.ParseAnalogV1([7, key, 99, 0]).Single() ==
            new RazerAnalogDepthSample(key, 99), "v1 byte depth");
        Reject<InvalidDataException>(() => DepthInput.ParseAnalogV1([7, key, 99]), "missing v1 terminator");
        Reject<InvalidDataException>(() => DepthInput.ParseAnalogV1([7, key]), "truncated v1 sample");

        static byte[] Frame(string hex, byte status = 2)
        {
            var report = new byte[91];
            report[1] = status;
            report[2] = tx;
            Convert.FromHexString(hex).CopyTo(report, 6);
            foreach (var value in report.AsSpan(3, 86)) report[89] ^= value;
            return report;
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException($"Analog wire QA failed: {label}.");
        }

        static void Reject<T>(Action action, string label) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Analog wire QA accepted {label}.");
        }
    }
}
#endif
