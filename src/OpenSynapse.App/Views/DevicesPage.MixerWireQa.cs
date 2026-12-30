#if DEBUG
using OpenSynapse.Windows.Protocols;
using OpenSynapse.Windows.Devices;
using System.ComponentModel;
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

        VerifyMixerSession();

        static void Frame(byte[] actual, int length, string hex)
        {
            var expected = new byte[length];
            Convert.FromHexString(hex).CopyTo(expected, 0);
            Check(actual.SequenceEqual(expected), $"053E frame {hex}");
        }
    }

    private static void VerifyMixerSession()
    {
        static void Reject(Func<Task> action)
        {
            try { action().GetAwaiter().GetResult(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Malformed report reached the mixer channel");
        }
        var route = MixerWire.Route;
        Check(route.Polling is { Sends: 1, Reads: 20, Wait: HidPollWait.AfterMiss } &&
            route.Deadline == HidDeadline.Reply && route.Auxiliary!.Polling is { Sends: 1, Reads: 3, Wait: HidPollWait.BetweenReads } &&
            route.Polling.Delay.TotalMilliseconds == 10 && route.Auxiliary.Polling.Delay.TotalMilliseconds == 10,
            "Feature and input poll immediately but have distinct retry timing");
        byte[] input = [9, 0, 1, 12, 34, 56, 78, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var writes = new List<byte[]>();
        var io = new HeaderQaChannel
        {
            OnOutput = report => writes.Add(report.ToArray()),
            Input = (length, id, attempt) =>
            {
                Check(length == 16 && id == 9, "status uses control input report 9");
                if (attempt == 1) throw new Win32Exception(31);
                return attempt == 3 ? input : new byte[length];
            },
            Receive = attempt => attempt switch
            {
                1 => throw new Win32Exception(31),
                2 => Convert.FromHexString("07020000000002008402"),
                3 => Convert.FromHexString("0702000000000200810102"),
                4 => Convert.FromHexString("07020000000003008258595A"),
                5 => Convert.FromHexString("07021F000000030082414243"),
                6 => Convert.FromHexString("07020000000002008403"),
                7 => Convert.FromHexString("070200000000030F8400007F"),
                _ => new byte[64],
            },
        };
        var channel = new HidFeatureSession(route, io);
        var mixer = new RazerMixer053EService(channel);
        try
        {
            Reject(() => channel.SendAsync(new byte[64], default));
            Reject(() => channel.SendOutputAsync(new byte[65], default));
            Check(io is { Feature: 0, Output: 0 }, "invalid requests cannot start the handshake");
            var state = mixer.ReadStateAsync().GetAwaiter().GetResult();
            Check(state is { Available: true, SerialNumber: "ABC", DeviceMode: 3, Brightness: 127, Hardware.Slider1: 12 } &&
                state.Firmware == new Version(1, 2) && io is { Inputs: 3, Feature: 4, Reads: 7, Output: 1 } &&
                writes.Single().SequenceEqual(MixerWire.CreateConnectHandshake()), "one handshake; failed and stale replies only repeat reads");
            channel.SendAsync(MixerWire.CreateSetChannelMute(5, true), default).GetAwaiter().GetResult();
            channel.SendOutputAsync(MixerWire.CreateMicMuteCompanion(true), default).GetAwaiter().GetResult();
            Check(io is { Feature: 5, Reads: 7, Output: 2, Inputs: 3 } && writes[^1][0] == 3,
                "feature setter and output companion each write once without polling");
            Check(channel.ReadStatusAsync(default).GetAwaiter().GetResult() is null && io.Inputs == 6,
                "three missed status polls do not write a request");
            Check(channel.QueryAsync(MixerWire.CreateGetFirmware(), [], default).GetAwaiter().GetResult() is null &&
                io is { Feature: 6, Reads: 27, Output: 2 }, "twenty missed replies do not reissue the query");
        }
        finally { mixer.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
#endif
