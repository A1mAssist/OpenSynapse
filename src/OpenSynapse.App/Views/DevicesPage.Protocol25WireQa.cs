#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyProtocol25WireData()
    {
        const byte tx = 0x1F;
        var levels = new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA };
        var reports = new (byte[] Source, string Bytes)[]
        {
            (RazerHeadsetAudioProtocol.GetFirmware(tx), "020081"),
            (RazerHeadsetAudioProtocol.GetSerialNumber(tx), "160082"),
            (RazerHeadsetAudioProtocol.GetEdition(tx), "030086"),
            (RazerHeadsetAudioProtocol.GetBatteryLevel(tx), "020780"),
            (RazerHeadsetAudioProtocol.GetChargingStatus(tx), "020784"),
            (RazerHeadsetAudioProtocol.GetEqPreset(tx, 2), "02088202"),
            (RazerHeadsetAudioProtocol.SetEqPreset(tx, 16, 2), "0208020210"),
            (RazerHeadsetAudioProtocol.GetEqBands(tx, false, 2), "09088402"),
            (RazerHeadsetAudioProtocol.GetEqBands(tx, true, 2), "0B088402"),
            (RazerHeadsetAudioProtocol.SetEqBands(tx, levels.AsSpan(0, 8), 2), "090804021122334455667788"),
            (RazerHeadsetAudioProtocol.SetEqBands(tx, levels, 2), "0B080402112233445566778899AA"),
            (RazerHeadsetAudioProtocol.GetBass(tx, 2), "02088702"),
            (RazerHeadsetAudioProtocol.SetBass(tx, 55, 2), "0208070237"),
            (RazerHeadsetAudioProtocol.GetMicMute(tx, 2), "02088802"),
            (RazerHeadsetAudioProtocol.SetMicMute(tx, true, 2), "0208080201"),
            (RazerHeadsetAudioProtocol.GetMicVolume(tx, 2), "02089702"),
            (RazerHeadsetAudioProtocol.SetMicVolume(tx, 55, 2), "0208170237"),
            (RazerHeadsetAudioProtocol.GetAudioInputControlState(tx), "0308960003"),
            (RazerHeadsetAudioProtocol.SetAudioInputControlState(tx, true), "030816000301"),
            (RazerHeadsetAudioProtocol.GetSpatialMode(tx), "02089000"),
            (RazerHeadsetAudioProtocol.SetSpatialMode(tx, 3), "0208100003"),
            (RazerHeadsetAudioProtocol.GetAudioOutputSource(tx), "02089101"),
            (RazerHeadsetAudioProtocol.SetAudioOutputSource(tx, 1), "0308110101"),
            (RazerHeadsetAudioProtocol.GetAudioIoStatus(tx), "05088B"),
            (RazerCarolAudioProtocol.GetLink(tx), "0100B8"),
            (RazerCarolAudioProtocol.GetExternalPower(tx), "0100B7"),
            (RazerCarolAudioProtocol.GetAutoSleep(tx), "030788"),
            (RazerCarolAudioProtocol.SetAutoSleep(tx, true), "030708000100"),
            (RazerCarolAudioProtocol.GetSleepSeconds(tx), "020783"),
            (RazerCarolAudioProtocol.SetSleepSeconds(tx, 1800), "0207030708"),
            (RazerCarolAudioProtocol.KeepAwake(tx), "0007A1"),
        };
        foreach (var (source, prefix) in reports)
        {
            var expected = new byte[91];
            expected[2] = tx;
            Convert.FromHexString(prefix).CopyTo(expected, 6);
            expected[89] = Xor(expected.AsSpan(3, 86));
            Check(source.SequenceEqual(expected), $"Protocol25 legacy source {prefix}");
            foreach (var (pid, length, id, start) in new (ushort, int, byte, int)[]
            {
                (0x0532, 65, 8, 3), (0x0548, 65, 8, 3), (0x05A3, 64, 8, 3),
                (0x0570, 65, 7, 1), (0x05A2, 65, 7, 1), (0x058E, 65, 7, 1),
            })
            {
                var frame = expected[..length];
                frame[0] = id;
                frame[^2] = Xor(frame.AsSpan(start, length - start - 2));
                Check(RazerProtocol25FeatureProtocol.CreateRequest(pid, source).SequenceEqual(frame),
                    $"Protocol25 {pid:X4} short frame {prefix}");
            }
        }

        var request = RazerProtocol25FeatureProtocol.CreateRequest(0x05A3, RazerHeadsetAudioProtocol.GetFirmware(tx));
        var reply = request.ToArray();
        reply[1] = 2;
        reply[6] = 3;
        reply[9] = 4;
        reply[10] = 17;
        reply[^2] ^= 0xFF;
        Check(RazerProtocol25FeatureProtocol.Matches(request, reply) &&
            RazerHeadsetAudioProtocol.ReadFirmware(reply) == new Version(4, 17), "Protocol25 Noa accepts variable size and ignores reply XOR");
        foreach (var offset in new[] { 0, 2, 7, 8 })
        {
            reply[offset] ^= 1;
            Check(!RazerProtocol25FeatureProtocol.Matches(request, reply), $"Protocol25 echo {offset}");
            reply[offset] ^= 1;
        }
        Check(!RazerProtocol25FeatureProtocol.Matches(request, reply.AsSpan(1)) &&
            !RazerProtocol25FeatureProtocol.Matches(request.AsSpan(1), reply.AsSpan(1)), "Protocol25 frame size");
        reply[6] = 54;
        Check(!RazerProtocol25FeatureProtocol.TryReadPayload(reply, out _), "Protocol25 payload must end before checksum");
        Reject(() => RazerHeadsetAudioProtocol.ReadFirmware(reply), "Protocol25 oversized payload rejected by audio parser");
        reply[6] = 53;
        Check(RazerProtocol25FeatureProtocol.TryReadPayload(reply, out var max) && max.Length == 53,
            "Protocol25 64-byte payload capacity");
        foreach (var (code, disposition) in new (byte, FeatureReplyDisposition)[]
        {
            (0, FeatureReplyDisposition.SendAgain), (1, FeatureReplyDisposition.ReadAgain), (2, FeatureReplyDisposition.Success),
            (3, FeatureReplyDisposition.SendAgain), (4, FeatureReplyDisposition.ReadAgain), (5, FeatureReplyDisposition.Unsupported),
            (0xFF, FeatureReplyDisposition.Failed),
        })
        {
            reply[1] = code;
            Check(RazerProtocol25FeatureProtocol.Matches(request, reply) &&
                RazerProtocol25FeatureProtocol.Disposition(reply) == disposition, $"Protocol25 status {code}");
        }

        request = RazerProtocol25FeatureProtocol.CreateRequest(0x0570, RazerCarolAudioProtocol.GetAutoSleep(tx));
        reply = request.ToArray();
        reply[1] = 2;
        reply[10] = 1;
        reply[11] = 0x2A;
        RazerCarolAudioProtocol.ValidateResponse(request, reply);
        Check(RazerCarolAudioProtocol.ReadAutoSleep(reply) == (true, (byte)0x2A), "Carol power reply");
        reply[6] = 4;
        Check(!RazerProtocol25FeatureProtocol.Matches(request, reply), "Protocol25 standard echoes size");
        Reject(() => RazerCarolAudioProtocol.ReadAutoSleep(reply), "Carol rejects an altered declared size");
        reply[6] = 3;
        reply[9] = 1;
        Reject(() => RazerCarolAudioProtocol.ValidateResponse(request, reply), "Carol rejects a different selector");
        reply[9] = 0;
        reply[1] = 4;
        Reject(() => RazerCarolAudioProtocol.ValidateResponse(request, reply), "Carol rejects a busy reply as final");
        Reject(() => RazerCarolAudioProtocol.ReadAutoSleep(reply), "Carol parser rejects busy status");

        request = RazerProtocol25FeatureProtocol.CreateRequest(0x0548, RazerHeadsetAudioProtocol.GetAudioIoStatus(tx));
        reply = request.ToArray();
        reply[9] = 1;
        reply[11] = 1;
        reply[13] = 1;
        Check(RazerHeadsetAudioProtocol.ReadAudioIoStatus(reply) == new RazerAudioIoStatus(true, false, true, false, true),
            "Leviathan expanded audio I/O status");
        reply[6] = 3;
        Check(RazerHeadsetAudioProtocol.ReadAudioIoStatus(reply) == new RazerAudioIoStatus(true, false, true, null, null),
            "Leviathan compact audio I/O status");

        static byte Xor(ReadOnlySpan<byte> bytes)
        {
            byte checksum = 0;
            foreach (var value in bytes) checksum ^= value;
            return checksum;
        }

        static void Reject(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException(message);
        }
    }
}
#endif
