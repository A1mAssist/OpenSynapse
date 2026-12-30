#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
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

        static void Check37(IReadOnlyList<byte[]> frames, params string[] hex)
        {
            Check(frames.Count == hex.Length, "Kraken sequence count");
            for (var i = 0; i < hex.Length; i++) Check(frames[i].SequenceEqual(Pad(hex[i], 37)), $"Kraken request {hex[i]}");
        }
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
