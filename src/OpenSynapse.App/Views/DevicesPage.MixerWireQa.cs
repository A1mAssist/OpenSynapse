#if DEBUG
using MixerWire = OpenSynapse.Windows.Protocols.RazerMixer053EProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyMixerWireData()
    {
        Frame(MixerWire.CreateGetFirmware(), 64, "070000000000020081");
        Frame(MixerWire.CreateGetSerialNumber(), 64, "07001F000000160082");
        Frame(MixerWire.CreateGetDeviceMode(), 64, "070000000000020084");
        Frame(MixerWire.CreateGetBrightness(2, 5), 64, "07001F000000030F840205");
        Frame(MixerWire.CreateSetChannelMute(5, true), 64, "07001F000000030810000501");
        Frame(MixerWire.CreateConnectHandshake(), 66, "045FFC001C");
        Frame(MixerWire.CreateMicMuteCompanion(true), 66, "031800C094C4C0");
        Frame(MixerWire.CreateMicMuteCompanion(false), 66, "031800C0944440");
        Frame(MixerWire.CreateSetMicEqEnabled(true), 66, "135FFC003440000091");
        Frame(MixerWire.CreateSetMicEqEnabled(false), 66, "135FFC003440000090");
        int[] trailers = [60, 120, 240, 500, 1000, 2000, 4000, 8000, 16000, 32000];
        for (var band = 0; band < trailers.Length; band++)
        foreach (var gain in new[] { -12, 0, 12 })
            Frame(MixerWire.CreateSetMicEqBand(band, gain), 66,
                $"135FFC00{112 + 4 * band:X2}00{gain & 63:X2}{trailers[band] + (gain == 0 ? 0 : 1):X4}");
        var frames = MixerWire.CreateSetBrightnessFrames(2, 0, 127);
        byte[] regions = [4, 5, 6, 7, 8, 9, 16, 10, 33, 32];
        Check(frames.Count == regions.Length, "053E region count");
        for (var i = 0; i < frames.Count; i++) Frame(frames[i], 64, $"07001F000000030F0402{regions[i]:X2}7F");
        Check(MixerWire.ReadSerialNumber(Convert.FromHexString("07021F000000030082410042")) == "AB" &&
            !MixerWire.MatchesSerialNumberResponse(Convert.FromHexString("070200000000030082410042")) &&
            MixerWire.ReadBrightness(Convert.FromHexString("070200000000030F8402057F")) == 127,
            "053E serial transaction and brightness reply");
        byte[] input = [9,0,0xA5,1,2,3,4,9,0,0,0,0,0,0,0,0];
        Check(MixerWire.TryReadHardwareStatus(input, out var status) && status is { Mute1: true, Mute2: false,
            Mute3: true, Mute4: false, Beep: true, MicMute: true, PhantomPower48V: true, MicJack: false, LineIn: true,
            Slider1: 1, Slider2: 2, Slider3: 3, Slider4: 4 } && !MixerWire.TryReadHardwareStatus(input[..15], out _),
            "053E physical flags and sliders");

        static void Frame(byte[] actual, int length, string hex)
        {
            var expected = new byte[length];
            Convert.FromHexString(hex).CopyTo(expected, 0);
            Check(actual.SequenceEqual(expected), $"053E frame {hex}");
        }
    }
}
#endif
