#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Camy = OpenSynapse.Windows.Protocols.RazerCamyT1Protocol;
using Kate = OpenSynapse.Windows.Protocols.RazerRipsawProtocol;
using Channel = OpenSynapse.Windows.Protocols.RazerRipsawChannel;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyVideoWireData()
    {
        VerifyOutputTransport();
        Check(Camy.Transport.Reads == 5 && Camy.Transport.Delay.TotalMilliseconds == 30 && Camy.Transport.Timeout?.TotalMilliseconds == 600 &&
            Camy.CommandOffset == 2 && Camy.ReportId == 0xF0, "CamyT1 input selector and timing");
        var commands = new[] { Camy.MicVolume, Camy.MicMute, Camy.MicHighPassFilter, Camy.MicLimiter };
        for (var i = 0; i < commands.Length; i++)
        {
            var command = commands[i];
            Check(command == i + 1 && Camy.CreateReadRequest(command).AsSpan().SequenceEqual<byte>(
                [0xF0, 0x10, command, 0, 0, 0, 0, (byte)(255 - i)]), "CamyT1 read checksum");
        }
        Check(Convert.ToHexString(Camy.CreateWriteRequest(Camy.MicVolume, 100)) == "F0000164000000AB" &&
            Convert.ToHexString(Camy.CreateWriteRequest(Camy.MicLimiter, 12)) == "F000040C00000000" &&
            Camy.ParseValue([0xF0, 0xFF, 0xA5, 37, 1, 2, 3, 4, 5], 0xA5) == 37, "CamyT1 write and permissive reply");
        Reject<InvalidDataException>(() => Camy.ParseValue([0xF0, 0, 1, 3, 4, 5, 6], 1));
        Reject<InvalidDataException>(() => Camy.ParseValue([0xFF, 0, 1, 3, 4, 5, 6, 7], 1));
        Reject<InvalidDataException>(() => Camy.ParseValue([0xF0, 0, 1, 3, 4, 5, 6, 7], 2));

        Check(Convert.ToHexString(Kate.CreateInit()) == "5A49544520546563682E20496E632E0000" &&
            Kate.Exchange.Polling.Timeout.TotalSeconds == 2 && Kate.Exchange.Polling.Delay == TimeSpan.Zero,
            "Ripsaw raw feature init");
        var reads = new[] { Kate.CreateReadMute(), Kate.CreateReadVolume(), Kate.CreateReadHdmiStatus(), Kate.CreateReadFirmware(),
            Kate.CreateReadSerialHigh(), Kate.CreateReadSerialLow(), Kate.CreateReadEdition() };
        byte[] readCodes = [0x26, 0x0B, 0x2D, 0x16, 0x18, 0x1A, 0x1C];
        for (var i = 0; i < reads.Length; i++)
            Check(reads[i].Length == 17 && reads[i][0] == 0x5A && reads[i][1] == readCodes[i] &&
                !reads[i].AsSpan(2).ContainsAnyExcept((byte)0), "Ripsaw read command");
        byte[] volumes = [0x0D, 0x0C, 0x0E, 0x0F, 0x10];
        var initial = Reply(2, 0, 0xFF, 1, 0);
        foreach (var channel in Enum.GetValues<Channel>())
        {
            var expected = new byte[17];
            expected[0] = 0x5A;
            expected[1] = volumes[(int)channel];
            expected[7] = 75;
            Check(Kate.CreateSetVolume(channel, 75).SequenceEqual(expected), "Ripsaw per-channel volume");
            expected[1] = 0x27;
            new byte[] { 1, 0, 1, 1, 0 }.CopyTo(expected, 7);
            expected[7 + (int)channel] ^= 1;
            var write = Kate.CreateSetMute(initial, channel, initial[6 + (int)channel] == 0);
            Check(write.SequenceEqual(expected) && Kate.MatchesMuteWrite(write, Reply(expected[7..12])), "Ripsaw mute read-modify-write");
        }
        Reject<ArgumentOutOfRangeException>(() => Kate.CreateSetVolume((Channel)100, 1));
        Reject<ArgumentOutOfRangeException>(() => Kate.CreateSetMute(initial, (Channel)(-1), true));
        Reject<InvalidDataException>(() => Kate.ReadMutes(initial[..16]));
        Reject<InvalidDataException>(() => Kate.ReadVolumes(new byte[17]));
        Reject<InvalidDataException>(() => Kate.ReadHdmiStatus([.. initial, 0]));

        var log = new List<byte>();
        var service = new RazerRipsawService("qa:video", (request, _) =>
        {
            log.Add(request[1]);
            return Task.FromResult(request[1] switch
            {
                0x26 => initial,
                0x0B => Reply(0, 55, 2, 3, 4),
                0x2D => Reply(2, 0x80, 7, 0x38, 4, 60),
                0x16 => Reply(1, 2, 255, 4),
                0x18 => Reply(65, 0, 66, 255, 67, 68, 69, 70),
                0x1A => Reply(32, 49, 50, 51, 52, 53, 54, 55, 56),
                0x1C => Reply(1, 0, 8),
                _ => Reply(),
            });
        });
        var state = service.ReadStateAsync().GetAwaiter().GetResult();
        Check(log.SequenceEqual(readCodes.Prepend((byte)0x49)) && state.Errors.Count == 0 &&
            state.Volumes[1] == 55 && state.Muted.SequenceEqual([true, false, true, true, false]) &&
            state.Hdmi == new RazerRipsawHdmiStatus(true, 1920, 1080, 60) && state.Firmware == "1.2.255.4" &&
            state.Serial == "ABCDE 1234567" && state.Edition == "1.0", "Ripsaw state without echo or checksum gate");
        log.Clear();
        service.SetVolumeAsync(Channel.Speaker, 55).GetAwaiter().GetResult();
        Reject<IOException>(() => service.SetVolumeAsync(Channel.Speaker, 54).GetAwaiter().GetResult());
        Reject<IOException>(() => service.SetMuteAsync(Channel.Speaker, true).GetAwaiter().GetResult());
        Check(log.SequenceEqual(new byte[] { 0x0C, 0x0B, 0x0C, 0x0B, 0x26, 0x27, 0x26 }), "Ripsaw write verification order");

        static byte[] Reply(params byte[] data)
        {
            var report = new byte[17];
            report[0] = 0x5A;
            report[1] = report[16] = 0xEE;
            data.CopyTo(report, 6);
            return report;
        }

        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }
    }
}
#endif
