#if DEBUG
using OpenSynapse.Windows.Protocols;
using P25 = OpenSynapse.Windows.Protocols.RazerProtocol25FeatureProtocol;
using Carol = OpenSynapse.Windows.Protocols.RazerCarolAudioProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyProtocol25WireData()
    {
        VerifyFeatureExchange();
        const byte tx = 0x1F;
        foreach (ushort id in new ushort[] { 0x0532, 0x0548, 0x05A3, 0x0570, 0x05A2, 0x058E, 0x05A6, 0x058C, 0x056A, 0x056F, 0x055C, 0xFFFF })
        {
            var noa = id is 0x0532 or 0x0548 or 0x05A3;
            var carol = id is 0x0570 or 0x05A2;
            var eightBand = id is 0x058E or 0x05A6 or 0x058C;
            Check(P25.UsesNoaEqualizer(id) == noa && P25.UsesTenBandEqualizer(id) == (noa || carol) &&
                P25.SupportsHidEqualizer(id) == (noa || carol || eightBand) &&
                P25.SupportsHidBass(id) == (noa || id is 0x058E or 0x05A6) &&
                P25.SupportsHidMicrophone(id) == (eightBand || id is 0x056A or 0x056F) &&
                P25.SupportsHidMicVolume(id) == eightBand && P25.SupportsHidAudioInput(id) == (id is 0x056F or 0x058E or 0x05A6) &&
                Carol.IsSupported(id) == carol && Carol.HasBattery(id) == (id == 0x0570) && Carol.HasExternalPower(id) == (id == 0x05A2),
                $"Protocol25 audio capability gates {id:X4}");
        }
        Check(P25.EncodeNoaEqBand(-13) == 0 && P25.EncodeNoaEqBand(0) == 50 && P25.EncodeNoaEqBand(1) == 54 &&
            P25.EncodeNoaEqBand(13) == 100 && P25.DecodeNoaEqBand(49) == 0 && P25.DecodeNoaEqBand(51) == 1,
            "Noa floor encode, ceil decode and clamping");
        Reject(() => P25.DecodeNoaEqBand(101), "Noa invalid percentage");
        Check(Carol.IsPreset(1) && Carol.IsPreset(2) && Carol.IsPreset(3) && Carol.IsPreset(16) &&
            !Carol.IsPreset(0) && !Carol.IsPreset(4) && Carol.EncodeBand(-1.25) == 0xF4 && Carol.EncodeBand(1.25) == 13 &&
            Carol.DecodeBand(0x80) == -12.8 && Carol.DecodeBand(0x7F) == 12.7, "Carol presets and signed EQ ties");
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -12.81, 12.71 })
        {
            try { Carol.EncodeBand(invalid); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException("Carol accepted an invalid signed EQ value.");
        }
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

        reply[1] = 2;
        reply[10] = 2;
        Reject(() => Carol.ReadAutoSleep(reply), "Carol invalid enable flag");
        reply = P25.CreateRequest(0x0570, Carol.GetSleepSeconds(tx));
        reply[1] = 2;
        reply[9] = 7;
        reply[10] = 8;
        Check(Carol.ReadSleepSeconds(reply) == 1800, "Carol sleep seconds BE");
        reply = P25.CreateRequest(0x0570, RazerHeadsetAudioProtocol.GetChargingStatus(tx));
        reply[1] = 2;
        foreach (byte code in new byte[] { 0, 1, 2, 3, 4, 5, 6, 255 })
        {
            reply[10] = code;
            Check(Carol.ReadCharging(reply) == (code is 1 or 4 or 5), $"Carol charging {code}");
        }
        reply[9] = 1;
        Reject(() => Carol.ReadCharging(reply), "Carol wrong battery ID");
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
