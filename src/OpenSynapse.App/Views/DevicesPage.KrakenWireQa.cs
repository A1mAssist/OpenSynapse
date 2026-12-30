#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Avnera = OpenSynapse.Windows.Protocols.RazerAvnera65Protocol;
using Kraken37 = OpenSynapse.Windows.Protocols.RazerHidKrakenProtocol;
using Kraken40 = OpenSynapse.Windows.Protocols.RazerKraken40LightingProtocol;
using KrakenBase = OpenSynapse.Windows.Protocols.RazerKrakenBaseProtocol;
using KrakenV4 = OpenSynapse.Windows.Protocols.RazerHidKrakenV4Protocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyKrakenWireData()
    {
        var rgb = new RazerHidColor(10, 20, 30);
        const RazerHidKrakenLayout rainie = RazerHidKrakenLayout.Rainie, kylie = RazerHidKrakenLayout.Kylie;
        Check37(Kraken37.CreateOff(rainie), "044001100800");
        Check37(Kraken37.CreateStatic(rainie, rgb, 128), "04400415DE0A141E80", "044001100801");
        Check37(Kraken37.CreateStatic(kylie, rgb, writeColor: false), "044001172D01");
        Check37(Kraken37.CreateCustom(kylie, rgb), "04400311890A141E", "044001172D01");
        Check37(Kraken37.CreateSpectrum(kylie), "044001172D05");
        Check37(Kraken37.CreateBreathing(kylie, [rgb]), "04400317410A141E", "044001172D0B");
        Check37(Kraken37.CreateBreathing(kylie, [rgb, rgb]), "04400317450A141E", "04400317490A141E", "044001172D19");
        Check37(Kraken37.CreateBreathing(kylie, [rgb, rgb, rgb]), "044003174D0A141E", "04400317510A141E", "04400317550A141E", "044001172D29");
        Check(Kraken37.Delay(Kraken37.CreateStatic(kylie, rgb)[0]).TotalMilliseconds == 45, "Kraken addressed delay");
        Reject<NotSupportedException>(() => Kraken37.CreateBreathing(rainie, [rgb, rgb]));
        Reject<ArgumentOutOfRangeException>(() => Kraken37.CreateRequest(0x40, 1, new byte[33]));
        Check37([KrakenBase.CreateFirmwareRequest(), KrakenBase.CreateSerialNumberRequest(), KrakenBase.CreateSerialNumberRequest(0x0520),
            KrakenBase.CreateHardwareIdRequest()], "0420020030", "0420167F00", "0420163FB0", "0420017F21");
        var read = KrakenBase.CreateHapticsControlRequest();
        var write = KrakenBase.CreateSetHapticsControlRequest(true, 6);
        Check(read[36] == 0x75 && write[36] == 0x6E && read[..36].SequenceEqual(Pad("608B", 36)) &&
            write[..36].SequenceEqual(Pad("608A010106", 36)), "KrakenBase haptics negative sum");
        Check(KrakenBase.MatchesHaptics([0x61,0x8A], 0x8A) && !KrakenBase.MatchesHaptics([0x61,0x8A], 0x8B) &&
            KrakenBase.ParseHapticsControl([0x61,0x8B,0,0,1,5]) == new RazerHapticsControlState(true, 5) &&
            !KrakenBase.ParseHapticsControl([0x61,0x8B,0,0,2,0]).Enabled, "KrakenBase getter/ACK distinction");
        Check(KrakenBase.ParseFirmware([0,0x34,0x12]) == new Version(1,2,3,4) &&
            KrakenBase.ParseFirmware([0,0x34,0x12], 0x0527) == new Version(18,52,0,0) &&
            KrakenBase.ParseFirmware([1,2]) is null && KrakenBase.ParseSerialNumber(Pad("00410042FF", 23)) == "AB" &&
            KrakenBase.ParseHardwareId([0, 99]) == 99 && KrakenBase.PadOutputReport(read, 64).AsSpan(37).ContainsAnyExcept((byte)0) == false,
            "KrakenBase product formats and padding");
        Reject<ArgumentOutOfRangeException>(() => KrakenBase.CreateSetHapticsControlRequest(true, 7));
        Reject<InvalidDataException>(() => KrakenBase.ParseHapticsControl([0x61,0x8A,0,0,1,5]));
        Reject<InvalidDataException>(() => KrakenBase.ParseHapticsControl([0x61,0x8B,0,0,1,7]));

        var dual = new RazerHidLightingSettings(RazerHidLightingEffect.BreathingDual, Primary: rgb, Secondary: new(255, 0, 9));
        Check37([Kraken40.CreateBrightness(0x0521,50), Kraken40.CreateBrightness(0x0526,50), Kraken40.CreateBrightness(0x0527,50)],
            "4002000F80", "40020080", "4002000080");
        Check37([Kraken40.CreateEffect(0x0521, dual), Kraken40.CreateEffect(0x0526, dual), Kraken40.CreateEffect(0x0527, dual),
            Kraken40.CreateEffect(0x0560, new(RazerHidLightingEffect.Custom))],
            "4001010F02020A141EFF0009", "400100020100FF00", "4001000002", "4001000F0800");
        Check37([Kraken40.CreateFrame(0x0526, rgb), Kraken40.CreateFrame(0x0527, rgb), Kraken40.CreateFrame(0x0554, rgb)],
            "40030A141E", "4003000A141E", "4003000A141E0A141E0A141E0A141E");
        Check(Kraken40.UsesStaticFrame(0x0527) && !Kraken40.UsesStaticFrame(0x0526) && !Kraken40.IsSupported(0xFFFF), "Kraken 40 product gates");
        Reject<ArgumentOutOfRangeException>(() => Kraken40.CreateBrightness(0x0526, 101));
        Reject<NotSupportedException>(() => Kraken40.CreateEffect(0x0521, new(RazerHidLightingEffect.AudioMeter)));

        foreach (var (frame, body) in new (byte[], string)[]
        {
            (KrakenV4.CreateConnect(), "04000000020000"), (KrakenV4.CreateForceChroma(true), "05000000E8000101"),
            (KrakenV4.CreateMabelChromaControl(true), "05000080C3000101"), (KrakenV4.CreateBrightness(50, true), "05000080C1000180"),
            (KrakenV4.CreateStatic(rgb)[1], "05000000C0000101"), (KrakenV4.CreateOff()[1], "05000000C0000101"),
            (KrakenV4.CreateWave()[0], "05000000C0000104"), (KrakenV4.CreateBreathing(rgb, 128)[0], "08000000C0000402050A0F"),
            (KrakenV4.CreateSpectrum()[0], "05000000C0000103"), (KrakenV4.CreateStarlight()[0], "05000000C0000107"),
            (KrakenV4.CreateFire()[0], "05000000C0000109"), (KrakenV4.CreateAudioMeter()[0], "05000000C000010A"),
            (KrakenV4.CreateWheel()[0], "05000000C000010C"),
        })
        {
            var expected = Pad("020060000000" + body, 64);
            for (var i = 0; i < 62; i++) expected[62] ^= expected[i];
            Check(frame.SequenceEqual(expected) && KrakenV4.ExpectsResponse(frame), $"Kraken V4 checked request {body}");
        }
        var row = KrakenV4.CreateStatic(rgb, 128, true, 2)[0];
        Check(row.SequenceEqual(Pad("0200600000000C0F03800000000001050A0F050A0F", 64)) && !KrakenV4.ExpectsResponse(row) &&
            KrakenV4.CreateCustomFrame(rgb, 16)[0][62] == 30 && KrakenV4.CreateOff()[0].SequenceEqual(Pad("020060000000210F03000000000008",64)),
            "Kraken V4 unchecksummed ring and black static");
        Reject<ArgumentOutOfRangeException>(() => KrakenV4.CreateCustomFrame(rgb, 17));
        var connect = KrakenV4.CreateConnect();
        var answer = Pad("020260000000000000000201", 64);
        Check(RazerKrakenWire.V4.IsConnect(connect) && !RazerKrakenWire.V4.IsConnect(row) && KrakenV4.IsCommandResponse(connect, answer),
            "Kraken V4 handshake and reply");
        foreach (var offset in new[] { 0, 2, 10, 11 })
        {
            answer[offset] ^= 1;
            Check(!KrakenV4.IsCommandResponse(connect, answer), $"Kraken V4 correlation field {offset}");
            answer[offset] ^= 1;
        }
        Check(!KrakenV4.IsCommandResponse(connect, answer[..63]) && RazerKrakenWire.V4.IsDongle(0x0574) && !RazerKrakenWire.V4.IsDongle(0x056B),
            "Kraken V4 length and direction");

        CheckAvnera(Avnera.CreateSerialRequests(), "FF0400F10C003BB5007F0000A0B01000", "FF0400F10284", "FD0400F10581A0B010");
        CheckAvnera(Avnera.CreateEditionRequests(), "FF0400F10C003BB5107F0000A0B00100", "FF0400F10284", "FD0400F10581A0B001");
        CheckAvnera(Avnera.CreateDockSerialRequests(), "FF0400000C002EC4007F000060C01000", "FF0400000284", "FD040000058160C010");
        CheckAvnera(Avnera.CreateDockEditionRequests(), "FF0400000C002EC4107F000060C00100", "FF0400000284", "FD040000058160C001");
        CheckAvnera([Avnera.CreateFirmwareRequest(), Avnera.CreateDockFirmwareRequest(), Avnera.CreateLinkStatusRequest(),
            Avnera.CreateBatteryRequest(), Avnera.CreateSidetoneRequest(), Avnera.CreateSilenceDetectionRequest(), Avnera.CreateHapticsRequest(),
            Avnera.CreateChromaEffectRequest(), Avnera.CreateChromaBrightnessRequest()], "FD0407F10502050000", "FD0407000502050000",
            "FD0400000581AAC601", "FD0412F10205", "FD0400F1058160B401", "FD0412F10241", "FD0402F1032000", "FD0412F10270", "FD0412F10271");
        CheckAvnera([Avnera.CreateSetSidetoneRequest(100), Avnera.CreateSetSidetoneRequest(100, 0x0528), Avnera.CreateSetSilenceDetectionRequest(true, 0x1234),
            Avnera.CreateSetHapticsRequest(true, 65535), Avnera.CreateSetChromaEffectRequest(RazerChromaEffect.Static, 1, 2, 3),
            Avnera.CreateSetChromaEffectRequest(RazerChromaEffect.CustomFrame, 1, 2, 3), Avnera.CreateSetChromaBrightnessRequest(50),
            Avnera.CreateSetChromaFrameRequest(1, 2, 3)], "FF040EF105010400EC", "FF040EF105010400EE", "FF0412F10541013412",
            "FF0402F10620016400", "FF0412F1067001010203", "FF0412F1067008000000", "FF0412F103717F", "FF0412F10572010203");
        Check(Avnera.ReadFirmware(Reply("FE07041F1402312E322E332E34")) == new Version(1,2,3,4) &&
            Avnera.ReadFirmware(Reply("FE07041F140231323334"), 0x051C) == new Version(1,2,3,4) &&
            Avnera.ReadDockFirmware(Reply("FE07040F1402342E332E322E31")) == new Version(4,3,2,1), "Avnera version formats");
        Check(Avnera.ReadSerialNumber(Reply("FE00041F1481A0B0004142FF43")) == "ABC" &&
            Avnera.ReadDockSerialNumber(Reply("FE00040F148160C0004142FF43")) == "ABC" &&
            Avnera.ReadEdition(Reply("FE00041F0581A0B009")) == 9 && Avnera.ReadDockEdition(Reply("FE00040F058160C007")) == 7 &&
            Avnera.ReadLinkStatus(Reply("FE00040F0581AAC601")) == 1, "Avnera dock/headset identity and link");
        var battery = Reply("FE12041F0805000008000057");
        Check(Avnera.ReadBattery(battery) == (87,true) && Avnera.ReadBattery(Pad("FF0A00FE12041F0805050000000032", 64)) == (50,true) &&
            Avnera.ReadSidetone(Reply("FE00041F058160B4D6")) == 50 && Avnera.ReadSidetone(Reply("FE00041F058160B4D7"),0x0528) == 50 &&
            Avnera.ReadSilenceDetection(Reply("FE12041F0541013412")) == (true, 0x1234) &&
            Avnera.ReadHaptics(Reply("FE02041F062001FFFF")) == new RazerHapticsControlState(true, 100), "Avnera charge, gain and LE word fields");
        Check(Avnera.ReadChromaEffect(Reply("FE12041F067001010203")) == (RazerChromaEffect.Static, 1,2,3) &&
            Avnera.ReadChromaBrightness(Reply("FE12041F03717F")) == 50, "Avnera color and brightness readback");
        foreach (var command in new[] { Avnera.CreateChromaBrightnessRequest(), Avnera.CreateSetChromaEffectRequest(RazerChromaEffect.Static,1,2,3),
            Avnera.CreateSetChromaFrameRequest(1,2,3) })
            Check(RazerAvnera65Transport.UsesLightingFeature(0x051A,64,command) && !RazerAvnera65Transport.UsesLightingFeature(0x051A,65,command) &&
                !RazerAvnera65Transport.UsesLightingFeature(0x0528,64,command), "Avnera lighting feature route");
        Check(!RazerAvnera65Transport.UsesLightingFeature(0x051A,64,Avnera.CreateBatteryRequest()), "Avnera battery remains output");
        Reject<ArgumentOutOfRangeException>(() => Avnera.CreateSetSidetoneRequest(101));
        Reject<InvalidDataException>(() => Avnera.ReadFirmware(Reply("FE07041F1402313233FF"), 0x051A));
        Reject<InvalidDataException>(() => Avnera.ReadDockEdition(Reply("FE00041F0581A0B009")));
        Reject<InvalidDataException>(() => Avnera.ReadBattery(Reply("FE12041F0805000008000065")));
        Reject<InvalidDataException>(() => Avnera.ReadBattery(battery[..14]));
        foreach (var offset in new[] { 0,1,3,4,5,6,7,8 })
        {
            battery[offset] ^= 1;
            Check(!Avnera.Matches(battery, Avnera.BatteryHeader), $"Avnera header {offset}");
            battery[offset] ^= 1;
        }

        static void Check37(IReadOnlyList<byte[]> frames, params string[] hex)
        {
            Check(frames.Count == hex.Length, "Kraken sequence count");
            for (var i = 0; i < hex.Length; i++) Check(frames[i].SequenceEqual(Pad(hex[i], 37)), $"Kraken request {hex[i]}");
        }
        static void CheckAvnera(IReadOnlyList<byte[]> frames, params string[] hex)
        {
            Check(frames.Count == hex.Length, "Avnera sequence count");
            for (var i = 0; i < hex.Length; i++) Check(frames[i].SequenceEqual(Pad("FF0A00" + hex[i], 64)), $"Avnera request {hex[i]}");
        }
        static byte[] Reply(string hex) => Pad("FF0F00" + hex, 65);
        static byte[] Pad(string hex, int length)
        {
            var frame = new byte[length];
            Convert.FromHexString(hex).CopyTo(frame, 0);
            return frame;
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            Check(false, $"Kraken accepted malformed report; expected {typeof(T).Name}");
        }
    }
}
#endif
