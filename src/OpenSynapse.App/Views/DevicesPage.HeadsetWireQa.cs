#if DEBUG
using OpenSynapse.Windows.Protocols;
using Seiren = OpenSynapse.Windows.Protocols.RazerSeirenV3ProProtocol;
using Headset = OpenSynapse.Windows.Protocols.RazerHeadsetAudioProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyHeadsetWireData()
    {
        const byte tx = 0x17;
        byte[] presets = [6, 7, 8, 9, 10, 16];
        foreach (var id in presets)
        {
            var preset = Seiren.PresetFor(id);
            var profile = Seiren.ProfileIdFor(preset);
            var found = Seiren.TryGetDefinition(preset, out var curve);
            Check(profile == Array.IndexOf(presets, id) + 1 && found == (id != 10), "Seiren factory preset coverage");
            if (!found) continue;
            var bands = Seiren.ForProfile(curve.Bands, profile);
            Check(curve.Bands.All(b => b.Profile == 0) && bands.Count == 8 && bands[7].BandStatus == 0 &&
                Seiren.HighPassDeviceState(curve.HighPassEnabled, curve.HighPassValue) == (id == 16 ? 0 : id is 7 or 8 ? 5 : 3),
                "Seiren curve, profile rebinding and HPF");
            if (id == 6) Check(Headset.SetParametricEqSetting(tx, bands[1]).SequenceEqual(
                GoldenFeature(tx, "09081A01000101015ED81405")), "Seiren podcast 350 Hz, -4 dB");
        }
        Check(!Seiren.IsPreset(11) && Seiren.ProfileIdForPresetId(11) == 6, "Seiren unknown preset fallback");
        var eq = new RazerParametricEqBand(3, 1, 7, 1, 0x1234, -15, 19, 4);
        var compressor = new RazerMicCompressor(3, 1, -24, 0x1234, 0x2345, 0x3456);
        byte[] statuses = [0, 1, 1, 0, 1, 0, 0, 1, 0, 1];
        var requests = new (byte[] Report, string Golden)[]
        {
            (Headset.GetParametricEqSetting(tx, 7, 1, 3), "09089A030107"),
            (Headset.SetParametricEqSetting(tx, eq), "09081A030107011234F11304"),
            (Headset.GetParametricEqStatus(tx, 3), "0B08A103"),
            (Headset.SetParametricEqStatus(tx, 3, statuses), "0B08210300010100010000010001"),
            (Headset.GetSeirenHighPassFilter(tx, 3), "02089503"),
            (Headset.SetSeirenHighPassFilter(tx, 3, 5), "0208150305"),
            (Headset.GetMicCompressor(tx, 3), "09089D03"),
            (Headset.SetMicCompressor(tx, compressor), "09081D0301E8123423453456"),
            (Headset.GetMicDeEsser(tx, 3), "02089E03"),
            (Headset.SetMicDeEsser(tx, 100, 3), "02081E0364"),
            (Headset.GetMicReverb(tx, 3), "03089F03"),
            (Headset.SetMicReverb(tx, RazerMicReverbRoomMode.Plate, 91, 3), "03081F03035B"),
            (Headset.GetMicLimiter(tx, 3), "0208A003"),
            (Headset.SetMicLimiter(tx, -60, 3), "02082003C4"),
            (Headset.GetMicReturnSwitch(tx, 3), "0208820300"),
            (Headset.SetMicReturnSwitch(tx, true, 3), "0208220301"),
            (Headset.GetAudioSource(tx, 3), "02088A03"),
            (Headset.SetAudioSource(tx, RazerAudioSource.Usb, 3), "02080A0304"),
            (Headset.GetNoiseSuppression(tx, 3), "02089C03"),
            (Headset.SetNoiseSuppression(tx, true, 3), "02081C0364"),
            (Headset.GetAnc(tx, 3), "01188603"),
            (Headset.SetAnc(tx, RazerAncState.Ambient, 77, 3), "03180603504D"),
            (Headset.GetAudioDnd(tx, 3), "01188503"),
            (Headset.SetAudioDnd(tx, 1, 3), "0218050301"),
            (Headset.GetAudioVoicePrompts(tx, profile: 3), "02189003FF"),
            (Headset.SetAudioVoicePrompts(tx, 1, 19, 3), "031810031301"),
            (Headset.GetAudioAutoPause(tx, 3), "01189E03"),
            (Headset.SetAudioAutoPause(tx, 1, 3), "02181E0301"),
            (Headset.GetAudioGestureControl(tx, 3), "0218A203"),
            (Headset.SetAudioGestureControl(tx, 1, 3), "0218220301"),
            (Headset.GetDolbyState(tx, 3), "0B088C03"),
            (Headset.SetDolbyState(tx, 1, 3), "0B080C0301"),
            (Headset.GetEqNightMode(tx, 3), "02089203"),
            (Headset.SetEqNightMode(tx, 1, 3), "0208120301"),
        };
        foreach (var (report, golden) in requests)
            Check(report.SequenceEqual(Frame(golden, 91, 0)), $"request {golden}");

        foreach (var length in new[] { 91, 65, 64 })
        {
            Check(Headset.ReadParametricEqSetting(Frame("09089A030107011234F11304", length)) == eq, "signed EQ gain and frequency");
            var status = Headset.ReadParametricEqStatus(Frame("0B08A10300010100010000010001", length));
            Check(status.Profile == 3 && status.Statuses.SequenceEqual(statuses), "parametric EQ statuses");
            Check(Headset.ReadMicCompressor(Frame("09089D0301E8123423453456", length)) == compressor, "signed dB and BE timings");
            Check(Headset.ReadMicDeEsser(Frame("02089E0364", length)) == 100 && Headset.ReadMicLimiter(Frame("0208A003C4", length)) == -60 &&
                Headset.ReadMicReturnSwitch(Frame("0208820301", length)), "microphone scalar values");
            Check(Headset.ReadSeirenHighPassFilter(Frame("0208950305", length)) == (3, 5) &&
                Headset.ReadMicReverb(Frame("03089F03035B", length)) == (RazerMicReverbRoomMode.Plate, 91), "HPF and reverb");
            Check(Headset.ReadAudioSource(Frame("02088A0304", length)) == RazerAudioSource.Usb &&
                Headset.ReadNoiseSuppression(Frame("02089C0364", length)) && !Headset.ReadAudioInputControlState(Frame("030896030300", length)),
                "noise strength and switch are independent");
            Check(Headset.ReadAnc(Frame("03188603504D", length)) == (RazerAncState.Ambient, 77) &&
                Headset.ReadAudioVoicePrompts(Frame("031890031301", length)) == (19, true), "ANC and prompts");
            Check(Headset.ReadAudioDnd(Frame("0218850301", length)) && !Headset.ReadAudioAutoPause(Frame("02189E0300", length)) &&
                Headset.ReadAudioGestureControl(Frame("0218A20301", length)) && Headset.ReadDolbyState(Frame("0B088C0301", length)) &&
                Headset.ReadEqNightMode(Frame("0208920301", length)), "headset switches");
            Check(Headset.ReadFirmware(Frame("0200810A0B", length)) == new Version(10, 11) &&
                Headset.ReadBatteryPercent(Frame("02078001FE", length)) == 99 && Headset.ReadChargingStatus(Frame("0207840001", length)), "identity and power");
            Check(Headset.ReadEqBands(Frame("0B08840300010100010000010001", length), true).SequenceEqual(statuses) &&
                Headset.ReadEqBands(Frame("090884030001010001000001", length), false).SequenceEqual(statuses.Take(8)), "EQ arrays");
            Check(Headset.ReadEqPreset(Frame("0208820310", length)) == 16 && Headset.ReadBass(Frame("0208870355", length)) == 85 &&
                Headset.ReadMicMute(Frame("0208880301", length)) && Headset.ReadMicVolume(Frame("0208970364", length)) == 100,
                "shared protocol-25 scalar replies");
            Reject<InvalidDataException>(() => Headset.ReadParametricEqSetting(Frame("08089A", length)), "short EQ record");
            Reject<InvalidDataException>(() => Headset.ReadMicCompressor(Frame("08089D", length)), "short compressor");
            Reject<InvalidDataException>(() => Headset.ReadMicReturnSwitch(Frame("010882", length)), "short return switch");
        }

        Check(Headset.ReadAnc(Frame("01188603504D")) == (RazerAncState.Ambient, 77) && Headset.ReadAudioDnd(Frame("0118850301")),
            "feature-91 replies retaining the request length");
        Reject<InvalidDataException>(() => Headset.ReadAnc(Frame("01188603504D", 65)), "compact ANC underflow");
        Check(Headset.ReadSerialNumber(Frame("160082044142430058")) == "ABC" &&
            Headset.ReadProtocol25SerialNumber(Frame("060082000141420043", 65)) == "AB" &&
            Headset.ReadProtocol25Edition(Frame("030086011122", 65)) == 17, "different serial formats and edition");
        Check(Headset.NextTransaction(0) == 1 && Headset.NextTransaction(30) == 31 && Headset.NextTransaction(31) == 0, "transaction wrap");
        Check(Headset.ReadSpatialMode(Frame("0208900003", 65)) == 3 && Headset.ReadAudioOutputSource(Frame("0208910101", 65)) == 1,
            "spatial and output profiles");
        Reject<InvalidDataException>(() => Headset.ReadAudioOutputSource(Frame("0208910001", 65)), "wrong output profile");
        Reject<InvalidDataException>(() => Headset.ReadSpatialMode(Frame("0208900004", 65)), "unknown spatial mode");
        Reject<InvalidDataException>(() => Headset.ReadAudioIoStatus(Frame("02088B", 65)), "truncated I/O status");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetSeirenHighPassFilter(tx, 0, 6), "HPF range");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetMicCompressor(tx, compressor with { Db = 1 }), "positive compressor dB");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetMicLimiter(tx, -61), "limiter range");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetMicDeEsser(tx, 101), "de-esser range");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetMicReverb(tx, (RazerMicReverbRoomMode)4, 50), "reverb mode");
        Reject<ArgumentOutOfRangeException>(() => Headset.SetAudioDnd(tx, 2), "invalid switch value");
        Reject<ArgumentException>(() => Headset.SetParametricEqStatus(tx, 0, new byte[9]), "wrong status count");
        Reject<ArgumentException>(() => Headset.SetEqBands(tx, new byte[9]), "unsupported EQ count");

        static byte[] Frame(string tuple, int length = 91, byte status = 2)
        {
            var frame = new byte[length];
            frame[0] = length switch { 64 => 8, 65 => 7, _ => (byte)0 };
            frame[1] = status;
            frame[2] = tx;
            Convert.FromHexString(tuple).CopyTo(frame, 6);
            var start = length == 65 ? 1 : 3;
            foreach (var value in frame.AsSpan(start, length - start - 2)) frame[^2] ^= value;
            return frame;
        }
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException($"Headset QA failed: {name}.");
        }
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Headset QA accepted {name}.");
        }
    }
}
#endif
