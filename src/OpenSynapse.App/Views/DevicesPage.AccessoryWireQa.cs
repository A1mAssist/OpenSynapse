#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Accessory = OpenSynapse.Windows.Protocols.RazerAccessoryProtocol;
using Sensor = OpenSynapse.Windows.Protocols.RazerProximitySensorProtocol;
using Dial = OpenSynapse.Windows.Protocols.RazerKnobProtocol;
using Dimming = OpenSynapse.Windows.Protocols.RazerSmartDimmingProtocol;
using Dock = OpenSynapse.Windows.Protocols.RazerDockAccessoryProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyAccessoryWireData()
    {
        const byte tx = 0x37;
        var stage = new RazerKnobStage(0, 1, 4, 0xA1, 0xB2, 0xC3);
        var calibration = Enumerable.Range(1, 48).Select(i => (byte)i).ToArray();
        foreach (var (actual, wire) in new (byte[], string)[]
        {
            (Sensor.CreateGetProximitySensorConfigurationRequest(tx, 2, 4), "0A0B850204"),
            (Sensor.CreateSetProximitySensorConfigurationRequest(tx, 2, 4, [1,2,3,4,5,6,7,8]), "0A0B0502040102030405060708"),
            (Sensor.CreateGetProximitySensorStateRequest(tx, 2, 4), "030B830204"),
            (Sensor.CreateSetProximitySensorStateRequest(tx, 2, 4, 1), "030B03020401"),
            (Sensor.CreateGetProximitySensorThresholdRequest(tx, 2, 4), "080B820204"),
            (Sensor.CreateSetProximitySensorThresholdRequest(tx, 2, 4, 0x0123, 0x4567, 0x89AB), "080B0202040123456789AB"),
            (Sensor.CreateGetProximitySensorLiftSettingRequest(tx, 2, 4), "040B8B0204"),
            (Sensor.CreateSetProximitySensorLiftSettingRequest(tx, 2, 4, 5, 1), "040B0B02040501"),
            (Sensor.CreateGetProximitySensorControlRequest(tx, 2, 4), "040B890204"),
            (Sensor.CreateSetProximitySensorControlRequest(tx, 2, 4, 0, 1), "040B0902040001"),
            (Sensor.CreateGetProximitySensorCalibrationDataRequest(tx, 2, 4), "320B880204"),
            (Sensor.CreateSetProximitySensorCalibrationDataRequest(tx, 2, 4, calibration), "320B080204" + Convert.ToHexString(calibration)),
            (Sensor.CreateSetProximitySensorCalibrationRequest(tx, 2, 4, 0x01A2, 0x1000, 0xABDE), "080B01020401A21000ABDE"),
            (Sensor.CreateGetProximitySensorLiftToTrackCalibrationDataRequest(tx, 2, 4), "120B8C0204"),
            (Sensor.CreateGetProximitySensorTrackToLiftCalibrationDataRequest(tx, 2, 4), "120B8D0204"),
            (Sensor.CreateSetProximitySensorLiftToTrackCalibrationDataRequest(tx, 2, 4, [9, 8]), "120B0C02040908"),
            (Sensor.CreateSetProximitySensorTrackToLiftCalibrationDataRequest(tx, 2, 4, [7, 6]), "120B0D02040706"),
            (Sensor.CreateGetSensorRotationRequest(tx, 2), "030B9402"),
            (Sensor.CreateSetSensorRotationRequest(tx, true, -44, 2), "030B140201D4"),
            (Dimming.CreateGetRequest(tx, 2), "03079302"),
            (Dimming.CreateSetRequest(tx, 2, true, RazerSmartDimmingMode.Quarter), "030713020101"),
            (Dial.CreateGetConfigurationRequest(tx, 2, 36), "3203920224"),
            (Dial.CreateSetConfigurationRequest(tx, 2, 36, [stage, new(1, 2, 8, 1, 2, 3)]), "3203120224000104A1B2C3010208010203"),
            (Dial.CreateGetModeRequest(tx, 2, 36), "0803930224"),
            (Dial.CreateSetModeRequest(tx, 2, 36, stage), "0803130224000104A1B2C3"),
            (Dock.CreateGetDockSync(2, 3, tx), "03038F0203"), (Dock.CreateSetDockSync(2, 3, true, tx), "03030F020301"),
            (Dock.CreateGetChargingEffect(2, tx), "010390"), (Dock.CreateSetChargingEffect(2, true, tx), "01031001"),
        }) Check(actual.SequenceEqual(Frame(wire)), $"accessory request {wire}");

        var config = Frame("0A0B850204");
        Check(Sensor.ParseConfiguration(Frame("0A0B850204010203040506070809", 2, 42), config).Parameters
            .SequenceEqual(calibration.Take(9)), "proximity extra parameter and rotated transaction");
        Check(Sensor.ParseThreshold(Frame("080B8202040123456789AB", 2), Frame("080B820204")) == new RazerProximitySensorThreshold(2,4,0x123,0x4567,0x89AB) &&
            Sensor.ParseState(Frame("030B83020401", 2), Frame("030B830204")).State == 1 &&
            Sensor.ParseLiftSetting(Frame("040B8B02040501", 2), Frame("040B8B0204")) == new RazerProximitySensorLiftSetting(2,4,5,1) &&
            Sensor.ParseControl(Frame("040B8902040001", 2), Frame("040B890204")) == new RazerProximitySensorControl(2,4,0,1), "proximity selectors and fields");
        Check(Sensor.ParseCalibrationData(Frame("320B880204" + Convert.ToHexString(calibration), 2), Frame("320B880204")).SequenceEqual(calibration) &&
            Sensor.ParseTrackingCalibrationData(Frame("120B8D0204" + Convert.ToHexString(calibration[..16]), 2), Frame("120B8D0204")).SequenceEqual(calibration.Take(16)),
            "proximity calibration widths");
        Check(Sensor.ParseSensorRotation(Frame("030B940201D4", 2), Frame("030B9402")) is { Angle: -44, IsAngleValid: true } &&
            !Sensor.ParseSensorRotation(Frame("030B940201D3", 2), Frame("030B9402")).IsAngleValid, "rotation signed boundary");
        Reject<ArgumentOutOfRangeException>(() => Sensor.CreateSetSensorRotationRequest(tx, false, 45));
        Reject<ArgumentOutOfRangeException>(() => Sensor.CreateSetProximitySensorConfigurationRequest(tx, 2, 4, calibration[..9]));
        Reject<ArgumentException>(() => Sensor.CreateSetProximitySensorCalibrationDataRequest(tx, 2, 4, calibration[..47]));
        Reject<ArgumentOutOfRangeException>(() => Sensor.CreateSetProximitySensorTrackToLiftCalibrationDataRequest(tx, 2, 4, calibration[..17]));
        Reject<InvalidOperationException>(() => Sensor.ParseConfiguration(Frame("0A0B850205", 2), config));
        Reject<InvalidOperationException>(() => Sensor.ParseConfiguration(Frame("0A0B850204", 1), config));
        Reject<InvalidOperationException>(() => Sensor.ParseConfiguration(Frame("090B850204", 2), config));
        Reject<InvalidOperationException>(() => Sensor.ParseConfiguration(Frame("510B850204", 2), config));
        var damaged = Frame("0A0B850204", 2);
        damaged[89] ^= 1;
        Reject<InvalidOperationException>(() => Sensor.ParseConfiguration(damaged, config));

        Check(Dimming.Parse(Frame("03079302FE02", 2), Frame("03079302")) == new RazerSmartDimmingState(2, 254, RazerSmartDimmingMode.Off),
            "dimming status is not the persisted enabled bit");
        Reject<InvalidDataException>(() => Dimming.Parse(Frame("030793030102", 2), Frame("03079302")));
        Reject<InvalidDataException>(() => Dimming.Parse(Frame("030793020103", 2), Frame("03079302")));
        Reject<ArgumentOutOfRangeException>(() => Dimming.CreateGetRequest(tx, 0));
        Reject<ArgumentOutOfRangeException>(() => Dimming.CreateSetRequest(tx, 2, true, (RazerSmartDimmingMode)3));
        var rows = Dial.ParseConfiguration(Frame("3203920224000104A1B2C3" + new string('0',72) + "010208010203", 2), Frame("3203920224"));
        Check(rows.ProfileId == 2 && rows.KnobId == 36 && rows.Stages.Count == 8 && rows.Stages[0] == stage &&
            rows.Stages[^1] == new RazerKnobStage(1,2,8,1,2,3) && Dial.ParseMode(Frame("0803930224000104A1B2C3", 2), Frame("0803930224")).Stage == stage,
            "dial records and terminal row");
        var eight = Dial.GetModeTable(0x028D)!;
        var nine = Dial.GetModeTable(0x02B3)!;
        Check(Dial.GetModeTable(0x02C4) == eight && Dial.GetModeTable(0xFFFF) == null &&
            eight.Find(4)?.Kind == RazerKnobModeKind.TrackSelector && nine.Find(4)?.Kind == RazerKnobModeKind.SwitchApps &&
            Dial.CreateModeStateFlags(eight, [stage])[1] == 1 && Dial.CreateModeStateFlags(nine, [stage])[4] == 1, "dial family mode tables");
        Reject<ArgumentOutOfRangeException>(() => Dial.CreateSetConfigurationRequest(tx, 2, 36, new RazerKnobStage[9]));
        Reject<InvalidOperationException>(() => Dial.ParseMode(Frame("0703930224", 2), Frame("0803930224")));

        foreach (var length in new[] { 65, 91 })
        {
            var request = Accessory.CreateRequest(length, 7, tx, 3, 3, 143, [2,3]);
            Check(request.SequenceEqual(Frame("03038F0203", length: length, id: 7)), $"accessory {length} checksum range");
            var reply = Frame("02038F0203", 2, tx, length, 7);
            Check(RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply), "accessory variable reply length");
            foreach (var index in new[] { 0, 2, 7, 8 })
            {
                reply[index] ^= 1;
                Check(!RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply, false), $"accessory echo {index}");
                reply[index] ^= 1;
            }
            foreach (byte value in new byte[] { 1,4 })
            {
                reply[1] = value;
                Check(!RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply) &&
                    RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply, false), "accessory retry and bypass");
            }
            reply[1] = 5;
            Reject<NotSupportedException>(() => RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply));
            reply[1] = 3;
            Reject<InvalidOperationException>(() => RazerAccessoryHidTransport.IsSuccessfulResponse(request, reply));
        }
        Check(Accessory.CreateRequest(65, 8, tx, 1, 3, 143, [2,3]).SequenceEqual(Frame("01038F0203", length: 65, id: 8)),
            "compact accessory retains bytes past declared size");
        var profiled = Accessory.CreateProfileRequest(tx, 2, 3, 1, 3, 143, [1]);
        Check(Accessory.MatchesProfileCommand(profiled, 3, 143, 2, 3) && !Accessory.MatchesProfileCommand(profiled, 3, 143, 2, 4) &&
            profiled[89] == (2 ^ 3 ^ 1 ^ 3 ^ 143 ^ 1), "accessory profile echo and CRC");
        Reject<ArgumentOutOfRangeException>(() => Accessory.CreateRequest(65, 7, tx, 56, 3, 143, []));
        Reject<ArgumentOutOfRangeException>(() => Accessory.CreateRequest(64, 7, tx, 3, 3, 143, []));
        Reject<InvalidDataException>(() => Accessory.Arguments(Frame("37038F", length: 65)));
        Reject<InvalidDataException>(() => Dock.ReadDockSync(Frame("03038F0204", 2), 2, 3));
        Reject<InvalidDataException>(() => Dock.ReadEnabled(Frame("000390", 2)));
        Check(Dock.Transaction(30) == 0xFE && Dock.Transaction(31) == 0xE0, "dock excludes broadcast transaction");
        var operations = new Queue<(string Send, string Receive)>(new[]
        {
            ("03030F000001", "03030F000001"), ("03038F", "03038F000001"),
            ("01031001", "01031001"), ("010390", "01039001"),
            ("010310", "010310"), ("010390", "01039001"),
        });
        byte next = 0xE0;
        var dock = new RazerDockAccessoryService(new(new(0x00F1, "offline-accessory-qa", 91, 0), exchange: (request, matches, validate, _) =>
        {
            var (send, receive) = operations.Dequeue();
            var response = Frame(receive, 2, next);
            Check(request.SequenceEqual(Frame(send, transaction: next++)) && matches(response) && validate, "dock readback sequence");
            return Task.FromResult(response);
        }));
        dock.SetDockSyncAsync(true).GetAwaiter().GetResult();
        dock.SetChargingEffectAsync(true).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(() => dock.SetChargingEffectAsync(false).GetAwaiter().GetResult());
        Check(operations.Count == 0, "dock failed readback rejected");

        // The dock declares only the bytes sent, even for a read with a longer reply.
        operations.Enqueue(("000792", "010792D0"));
        operations.Enqueue(("01078800", "0207880001"));
        operations.Enqueue(("01071250", "01071250"));
        operations.Enqueue(("0207080000", "0207080000"));
        next = 0;
        RazerAccessoryCommandClient Client(ushort pid) => new(new(pid, "offline-accessory-qa", 91, 0), exchange: (request, matches, validate, _) =>
        {
            var (send, receive) = operations.Dequeue();
            var response = Frame(receive, 2, next);
            Check(request.SequenceEqual(Frame(send, transaction: next++)) && matches(response) && validate, "accessory transaction: " + send);
            return Task.FromResult(response);
        });
        var power = new RazerDockPowerService(Client(0x00A4));
        Check(power.ReadAsync().GetAwaiter().GetResult() == new RazerDockPowerState(true, true, 80, true, true, null), "power dock flags");
        power.SetChargeLimiterAsync(false, 80).GetAwaiter().GetResult();
        power.SetAutoSleepAsync(false).GetAwaiter().GetResult();
        Reject<ArgumentOutOfRangeException>(() => power.SetChargeLimiterAsync(true, 49));
        Check(operations.Count == 0 && !RazerDockPowerProtocol.TryReadAutoSleep(Frame("010788"), out _), "power dock short reply");

        next = 0;
        operations.Enqueue(("01170C01", "01170C01"));
        operations.Enqueue(("00178C", "01178C01"));
        operations.Enqueue(("01171214", "01171214"));
        operations.Enqueue(("001792", "01179215"));
        operations.Enqueue(("02170D0303", "02170D0303"));
        operations.Enqueue(("00178D", "02178D0003"));
        operations.Enqueue(("0217160104", "0217160104"));
        operations.Enqueue(("001796", "0217960103"));
        var pod = new RazerControlPodAccessoryService(Client(0x0567));
        pod.SetRollerDirectionAsync(1).GetAwaiter().GetResult();
        pod.SetLowBatteryPercentAsync(20).GetAwaiter().GetResult();
        pod.SetHomeScreenActiveItemAsync(3).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(() => pod.SetScreensaverAsync(1, 4).GetAwaiter().GetResult());
        Reject<InvalidDataException>(() => RazerControlPodAccessoryProtocol.ReadHomeItem(Frame("01178D03")));
        Check(operations.Count == 0, "Control Pod readback order");

        next = 0;
        operations.Enqueue(("0208110002", "0208110002"));
        operations.Enqueue(("020891", "01089102"));
        operations.Enqueue(("0208060032", "0208060032"));
        operations.Enqueue(("020886", "0208860033"));
        operations.Enqueue(("04080400010203", "04080400010203"));
        var soma = new RazerSpeakerAccessoryService(new RazerAccessoryCommandClient(new(0x0F64, "offline-soma", 65, 7),
            exchange: (request, matches, validate, _) =>
            {
                var (send, receive) = operations.Dequeue();
                var response = Frame(receive, 2, next, 65, 7);
                Check(request.SequenceEqual(Frame(send, 0, next++, 65, 7)) && matches(response) && validate, "Soma: " + send);
                return Task.FromResult(response);
            }));
        soma.SetOutputSourceAsync(2).GetAwaiter().GetResult();
        soma.SetVolumeAsync(50).GetAwaiter().GetResult();
        soma.SetEqBandsAsync([1, 2, 3]).GetAwaiter().GetResult();
        Reject<ArgumentOutOfRangeException>(() => soma.SetEqBandsAsync(new int[11]).GetAwaiter().GetResult());
        Check(operations.Count == 0, "Soma short-set and compact readback");

        operations.Enqueue(("0B080C0001", "0B080C"));
        operations.Enqueue(("0B088C", "0B088C0001"));
        operations.Enqueue(("090804000102030405060708", "090804"));
        operations.Enqueue(("090884", "090884000102030405060708"));
        operations.Enqueue(("020807002A", "020807"));
        operations.Enqueue(("020887", "020887012A"));
        var nommo = new RazerSpeakerAccessoryService(0x0518, (request, _) =>
        {
            var (send, receive) = operations.Dequeue();
            Check(request.SequenceEqual(Frame(send, 0, 31)), "Nommo Pro: " + send);
            return Task.FromResult(Frame(receive, 2, 31));
        }, (_, _, _) => throw new InvalidOperationException("Unexpected speaker endpoint access."));
        nommo.SetNommoDolbyAsync(true, default).GetAwaiter().GetResult();
        nommo.SetEqBandsAsync([1,2,3,4,5,6,7,8]).GetAwaiter().GetResult();
        Reject<InvalidDataException>(() => nommo.SetBassAsync(42).GetAwaiter().GetResult());
        Reject<ArgumentOutOfRangeException>(() => nommo.SetEqBandsAsync(new int[10]).GetAwaiter().GetResult());
        Check(operations.Count == 0, "Nommo profile echo, Dolby and EQ readback");

        static byte[] Frame(string wire, byte status = 0, byte transaction = tx, int length = 91, byte id = 0)
        {
            var result = new byte[length];
            result[0] = id;
            result[1] = status;
            result[2] = transaction;
            Convert.FromHexString(wire).CopyTo(result, 6);
            for (var i = length == 91 ? 3 : 1; i < length - 2; i++) result[^2] ^= result[i];
            return result;
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            Check(false, $"Expected {typeof(T).Name} for malformed accessory data");
        }
    }
}
#endif
