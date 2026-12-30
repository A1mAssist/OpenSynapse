#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Cooling = OpenSynapse.Windows.Protocols.RazerCoolingPadProtocol;
using Thermal = OpenSynapse.Windows.Protocols.RazerThermalAccessoryProtocol;
using CoreX = OpenSynapse.Windows.Protocols.RazerEgpuFanProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyThermalAccessoryWireData()
    {
        foreach (var (frame, wire) in new (byte[], string)[]
        {
            (Cooling.CreateGetSpeedRequest(), "030D810105"),
            (Cooling.CreateGetCurrentSpeedRequest(), "030D880105"),
            (Cooling.CreateSetSpeedRequest(2700), "030D01010536"),
            (Cooling.CreateSetCurveSpeedRequest(1699), "030D01010521"),
            (Cooling.CreateGetFanInformationRequest(), "0C0D8301"),
            (Cooling.CreateGetCoolingModeRequest(), "030D9001"),
            (Cooling.CreateSetFixedModeRequest(RazerCoolingPadFixedMode.High, 3200), "030D10010240"),
            (Cooling.CreateSetSmartModeRequest(RazerCoolingPadSmartMode.Balanced), "030D10000400"),
            (Cooling.CreateGetLightingRegionsRequest(), "500F80"),
            (Cooling.CreateGetLightingEffectsRequest(7), "500F8107"),
            (Cooling.CreateGetLightingEffectRequest(7), "500F820007"),
            (Cooling.CreateGetLightingBrightnessRequest(7), "030F840007"),
            (Cooling.CreateSetLightingBrightnessRequest(7, 50), "030F0400077F"),
            (Cooling.CreateSetLightingEffectRequest(7, 2, 1, 3, [10, 20, 30]), "090F020007020103010A141E"),
        })
        {
            Check(frame.SequenceEqual(Feature(wire)), $"cooling pad {wire}");
            Check(RazerThermalAccessoryWire.Pad.IsFanWrite(frame) == (wire.StartsWith("030D01") || wire.StartsWith("030D10")),
                $"cooling pad ownership gate {wire}");
        }
        Check(Cooling.ParseTargetWriteEcho(Feature("030D01010536", true), 2700) == 2700 &&
            Cooling.ParseTargetRpm(Feature("030D81010500", true)) == 0 &&
            Cooling.ParseCurrentSpeedRaw(Feature("030D880105DB", true)) == 0xDB, "pad target versus raw rotor speed");
        Check(Cooling.ParseCoolingMode(Feature("020D900004", true), 0) == new RazerCoolingPadCoolingMode(0, 4, 0, 0) &&
            Cooling.ParseCoolingMode(Feature("030D90010240", true)) == new RazerCoolingPadCoolingMode(1, 2, 64, 3200),
            "pad short firmware and full preset replies");
        Check(Cooling.ParseFanInformation(Feature("0C0D830101230504560789", true)) == new RazerCoolingPadFanInformation(0x123, 5, 0x456, 0x789),
            "pad timing fields");
        Check(Cooling.ParseLightingRegions(Feature("0A0F800102030405060708090A", true))[1] == new RazerCoolingPadLightingRegion(6, 7, 8, 9, 10) &&
            Cooling.ParseLightingEffectIds(Feature("040F8107020009", true), 7).SequenceEqual(new byte[] { 2, 9 }) &&
            Cooling.ParseLightingBrightness(Feature("030F8400077F", true), 7) == 50, "pad lighting discovery and rounding");
        var effect = Cooling.ParseLightingEffect(Feature("090F820007020103010A141E", true), 7);
        Check(effect.EffectId == 2 && effect.Flags == 1 && effect.Rate == 3 && effect.Colors.SequenceEqual(new byte[] { 10, 20, 30 }) &&
            Cooling.LightingFlagsFor(4, 0) == 2 && Cooling.LightingFlagsFor(13, 1) == 2 && Cooling.LightingFlagsFor(8) == 10 &&
            Cooling.LightingRateFor(9) == 90, "pad lighting payload and flags");
        Reject<ArgumentOutOfRangeException>(() => Cooling.CreateSetSpeedRequest(1651));
        Reject<ArgumentOutOfRangeException>(() => Cooling.CreateSetSpeedRequest(2750));
        Reject<ArgumentOutOfRangeException>(() => Cooling.CreateSetCoolingModeRequest(4, 1, 0));
        Reject<InvalidOperationException>(() => Cooling.ParseTargetWriteEcho(Feature("030D01010535", true), 2700));
        Reject<InvalidOperationException>(() => Cooling.ParseCoolingMode(Feature("020D900102", true)));
        Reject<InvalidOperationException>(() => Cooling.ParseTargetRpm(Feature("030D81010620", true)));
        Reject<InvalidDataException>(() => Cooling.ParseLightingEffect(Feature("080F820007020103010A14", true), 7));
        Reject<InvalidDataException>(() => Cooling.ParseLightingBrightness(Feature("030F8400087F", true), 7));

        foreach (var (frame, wire) in new (byte[], string)[]
        {
            (Thermal.CreatePwmGetFanSpeed(1, 12), "060D81010C"),
            (Thermal.CreatePwmSetFanSpeed(1, 12, 3000), "060D01010C3C"),
            (Thermal.CreatePwmGetFanInformation(1), "080D8301"),
            (Thermal.CreatePwmGetDutyCycle(1, 12), "030D8D010C"),
            (Thermal.CreatePwmSetDutyCycle(1, 12, 100), "030D0D010C64"),
            (Thermal.CreatePwmGetMode(1, 12), "040D82010C"),
            (Thermal.CreatePwmSetMode(1, 12, 7), "040D02010C0700"),
        }) Check(frame.SequenceEqual(Feature(wire, length: 65, reportId: 7)), $"PWM {wire}");
        Check(Thermal.PwmThermalId(1) == 5 && Thermal.PwmThermalId(8) == 12, "PWM fan identities");
        Check(Thermal.ReadPwmSpeed(Feature("060D81010C05DC04B0", true), 1, 12) == (1200, 1500), "PWM actual and target are big-endian RPM");
        Reject<ArgumentOutOfRangeException>(() => Thermal.PwmThermalId(9));
        Reject<ArgumentOutOfRangeException>(() => Thermal.ToPwmUnits(3050));
        Reject<ArgumentOutOfRangeException>(() => Thermal.CreatePwmSetMode(1, 5, 3));
        Reject<InvalidDataException>(() => Thermal.ReadPwmDutyCycle(Feature("030D8D010C65", true), 1, 12));
        Reject<InvalidDataException>(() => Thermal.ReadPwmSpeed(Feature("050D81010C05DC04", true), 1, 12));

        foreach (var (frame, wire) in new (byte[], string)[]
        {
            (Thermal.CreateHanboGetDeviceInfo(), "000101"), (Thermal.CreateHanboGetFanInfo(), "002001"),
            (Thermal.CreateHanboGetPumpInfo(), "001201"), (Thermal.CreateHanboGetFanCurve(), "002401"),
            (Thermal.CreateHanboGetPumpCurve(), "001601"), (Thermal.CreateHanboSetFan(1, 70), "0022010146"),
            (Thermal.CreateHanboSetPump(3, 100), "0014010364"), (Thermal.CreateHanboGetLedBrightness(), "007201"),
            (Thermal.CreateHanboSetLedBrightness(1, 60), "007001013C"),
            (Thermal.CreateHanboSetCpuGpuTemperature(44, 82), "00C0012C0052"),
            (Thermal.CreateHanboSetFanCurve([1,2,3,4,5,6,7,8,9], 2), "0026010200010203040506070809"),
            (Thermal.CreateHanboSetPumpCurve([1,2,3,4,5,6,7,8,9]), "0018010000010203040506070809"),
        }) Check(frame.SequenceEqual(Padded(wire, 65)), $"Hanbo {wire}");
        var pump = Padded("13020103002A0505DC504E", 64);
        Check(Thermal.ReadHanboPump(pump) is { CurrentRpm: 1500, TemperatureC: 42.5, Mode: 3, TargetDuty: 80, ActualDuty: 78, Connected: true },
            "Hanbo pump temperature and RPM");
        pump[5] = 255;
        Check(Thermal.ReadHanboPump(pump).TemperatureC is null, "Hanbo unavailable temperature");
        Check(Thermal.ReadHanboFan(Padded("21020101020004B0504D", 64)) is { CurrentRpm: 1200, Mode: 2, ActualDuty: 77 } &&
            Thermal.ReadCurve(Padded("2502010203040506070809", 64)).SequenceEqual(new byte[] { 1,2,3,4,5,6,7,8,9 }), "Hanbo fan and curve");
        Reject<InvalidOperationException>(() => Thermal.ValidateHanboAck(Padded("230200", 64)));
        Reject<InvalidDataException>(() => Thermal.ReadHanboFan(pump));
        Reject<ArgumentOutOfRangeException>(() => Thermal.CreateHanboSetPump(2, 101));
        Reject<ArgumentException>(() => Thermal.CreateHanboSetFanCurve([1,2,3,4,5,6,7,8,101]));
        VerifyStream();

        Check(CoreX.ReadFanSpeed(Feature("040D8100060AF0", true)) == 2800 &&
            CoreX.ReadFanInformation(Feature("0C0D830000000000000A0000001C00", true)) == (1000, 2800) &&
            CoreX.ReadChassisTemperature(Feature("020D850131", true)) == 49 &&
            CoreX.ReadChassisTemperature(Feature("020D850231", true)) is null, "Core X V2 big-endian RPM and sensor count");
        Reject<InvalidDataException>(() => CoreX.ReadFanSpeed(Feature("040D8100050AF0", true)));
        Reject<InvalidDataException>(() => CoreX.ReadFanMode(Feature("030D82000603", true)));
        Reject<InvalidDataException>(() => CoreX.ReadFanInformation(Feature("0C0D830000000000001D0000001C00", true)));
        VerifyClient(65, 7);
        VerifyClient(91, 0);

        static void VerifyStream()
        {
            var plan = RazerThermalAccessoryWire.Elsa.Transport;
            Check(plan.Timeout == TimeSpan.FromSeconds(2) && plan.GateTimeout == plan.Timeout && plan.Sends == 1 &&
                plan.UntilMatch && !plan.Supports(63, 65) && !plan.Supports(66, 65) && !plan.Supports(64, 64),
                "Hanbo stream and endpoint deadlines, report sizes and single write");
            var path = $"qa-thermal-{Guid.NewGuid():N}";
            var writes = new List<byte[]>();
            var replies = new Queue<byte[]>();
            var closes = 0;
            var input = 65;
            var cancelOnEmpty = false;
            using var cancel = new CancellationTokenSource();
            var transport = new HidOutputTransport(RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, (_, method, query) =>
            {
                Check(method == HidOutputMethod.Stream && query, "Hanbo output/input requires one stream handle");
                var thread = Environment.CurrentManagedThreadId;
                var wrote = false;
                return new OutputQaChannel(frame =>
                {
                    Check(!wrote && thread == Environment.CurrentManagedThreadId, "single write on the opening thread");
                    wrote = true;
                    writes.Add(frame);
                }, buffer =>
                {
                    Check(wrote && thread == Environment.CurrentManagedThreadId && buffer.Length == input,
                        "poll the same handle and descriptor on the writing thread");
                    if (replies.Count == 0 && cancelOnEmpty)
                    {
                        cancel.Cancel();
                        return buffer.Length;
                    }
                    if (!replies.TryDequeue(out var reply)) throw new IOException("Unexpected thermal stream read.");
                    reply.CopyTo(buffer, 0);
                    return reply.Length;
                }, () => closes++);
            });
            var service = new RazerThermalAccessoryService(path, input, 70, transport);
            for (var i = 0; i < 12; i++) replies.Enqueue(Padded(i % 2 == 0 ? "230100" : "220200", 64));
            replies.Enqueue(Padded("00230201", 65));
            replies.Enqueue(Padded("21020101020004B0504D", 64));
            service.SetHanboModeAsync(RazerThermalChannelKind.Fan, 2, 80).GetAwaiter().GetResult();
            Check(writes.Count == 2 && closes == 2 && replies.Count == 0 && writes[0].SequenceEqual(Padded("0022010250", 70)) &&
                writes[1].SequenceEqual(Padded("002001", 70)), "skip interleaved reports without resending; normalize both reply sizes");
            replies.Enqueue(Padded("230201", 64));
            replies.Enqueue(Padded("21020101020004B0504D", 64));
            Reject<InvalidOperationException>(() => service.SetHanboModeAsync(RazerThermalChannelKind.Fan, 2, 79).GetAwaiter().GetResult());
            replies.Enqueue(Padded("230200", 64));
            Reject<InvalidOperationException>(() => service.SetHanboModeAsync(RazerThermalChannelKind.Fan, 2, 80).GetAwaiter().GetResult());
            Check(writes.Count == 5 && replies.Count == 0, "negative ACK ends the command before readback");
            foreach (var invalid in new[] { Padded("017302", 65), new byte[63], Array.Empty<byte>() })
            {
                replies.Enqueue(invalid);
                Reject<InvalidDataException>(() => service.ReadHanboLedBrightnessAsync().GetAwaiter().GetResult());
            }
            input = 64;
            service = new(path, input, 65, transport);
            replies.Enqueue(Padded("710200", 64));
            replies.Enqueue(Padded("7302003C", 64));
            service.SetHanboLedBrightnessAsync(RazerThermalChannelKind.Fan, 60).GetAwaiter().GetResult();
            Check(writes.Count == 10 && writes[8].SequenceEqual(Padded("007001013C", 65)) && replies.Count == 0,
                "brightness has no status byte; verify with readback instead");
            cancelOnEmpty = true;
            replies.Enqueue(Padded("230201", 64));
            Reject<OperationCanceledException>(() => service.ReadHanboLedBrightnessAsync(cancel.Token).GetAwaiter().GetResult());
            Check(writes.Count == 11 && closes == 11 && cancel.IsCancellationRequested, "cancel between reports without another write");
        }

        static void VerifyClient(int length, byte reportId)
        {
            var expected = new Queue<(string Request, string Response)>(new[]
            {
                ("060D01010C1E", "060D01010C1E"), ("060D81010C", "060D81010C05DC04B0"),
                ("040D02010C07", "040D02010C07"), ("040D82010C", "040D82010C07"),
                ("030D0D010C46", "030D0D010C46"), ("030D8D010C", "030D8D010C46"),
            });
            byte tx = 0;
            var pwm = new RazerThermalAccessoryService(Client(0x0F3C), pwmCommandSettleDelay: TimeSpan.Zero);
            Check(pwm.SetPwmSpeedAsync(8, 1500).GetAwaiter().GetResult() == 1500, "PWM target readback");
            pwm.SetPwmModeAsync(8, 7).GetAwaiter().GetResult();
            Check(pwm.SetPwmDutyCycleAsync(8, 70).GetAwaiter().GetResult() == 70 && expected.Count == 0, "PWM duty readback");
            if (length == 65) return;
            tx = 0;
            expected.Enqueue(("040D820006", "040D82000600"));
            expected.Enqueue(("060D810006", "060D81000605DC"));
            expected.Enqueue(("0C0D8306", "0C0D830000000000000A0000001C00"));
            expected.Enqueue(("500D85", "020D850131"));
            expected.Enqueue(("060D02000601", "060D02000601"));
            expected.Enqueue(("060D01000607D0", "060D01000607D0"));
            expected.Enqueue(("060D810006", "060D81000607D0"));
            expected.Enqueue(("040D820006", "040D82000601"));
            var service = new RazerEgpuFanService(Client(0x0F51));
            var rpm = service.ApplyCurveAsync([new(50, 2000)], 50, RazerEgpuTemperatureSource.Gpu, 1000, 2800).GetAwaiter().GetResult();
            Check(rpm == 2000 && expected.Count == 0, "Core X curve command/readback sequence");

            RazerAccessoryCommandClient Client(ushort product) => new(new(product, "offline-thermal-qa", length, reportId),
                open: ReplayFeature(request =>
                {
                    var (send, receive) = expected.Dequeue();
                    Check(request.SequenceEqual(Feature(send, false, length, reportId, tx)), $"thermal endpoint {length} {send}");
                    return Feature(receive, true, length, reportId, tx++);
                }));
        }

        static byte[] Feature(string wire, bool response = false, int length = 91, byte reportId = 0, byte transaction = 0x1F)
        {
            var frame = new byte[length];
            frame[0] = reportId;
            frame[1] = response ? (byte)2 : (byte)0;
            frame[2] = transaction;
            Convert.FromHexString(wire).CopyTo(frame, 6);
            for (var i = length == 91 ? 3 : 1; i < length - 2; i++) frame[^2] ^= frame[i];
            return frame;
        }
        static byte[] Padded(string wire, int length)
        {
            var frame = new byte[length];
            Convert.FromHexString(wire).CopyTo(frame, 0);
            return frame;
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            Check(false, $"Thermal accessory accepted invalid input, expected {typeof(T).Name}");
        }
    }
}
#endif
