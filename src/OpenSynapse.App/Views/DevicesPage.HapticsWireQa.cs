#if DEBUG
using OpenSynapse.Windows.Protocols;
using Avnera = OpenSynapse.Windows.Protocols.RazerHapticsProtocol;
using Billie = OpenSynapse.Windows.Protocols.RazerBillieHapticsProtocol;
using Marci = OpenSynapse.Windows.Protocols.RazerHeadsetAudioProtocol;
using Sensa = OpenSynapse.Windows.Protocols.RazerSensaHapticsProtocol;
using Vest = OpenSynapse.Windows.Protocols.RazerHapticsAccessoryProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyHapticsWireData()
    {
        const byte tx = 0xAC;
        var get = Avnera.CreateGetHapticsControlRequest(tx);
        var reports = new (byte[] Report, byte Tx, string Tuple)[]
        {
            (get, tx, "000482"),
            (Avnera.CreateSetHapticsControlRequest(tx, true, 0xABCD), tx, "03040201CDAB"),
            (Vest.CreateGetMode(), 31, "001687"),
            (Vest.CreateSetMode(3), 31, "01160703"),
            (Vest.CreateGetIntensity(), 31, "0016A5"),
            (Vest.CreateSetIntensity(false, 87), 31, "0216250057"),
            (Vest.CreateGetScalar(Vest.GetGain), 31, "031688000000"),
            (Vest.CreateSetScalar(Vest.SetGain, 0x4567, 0x0123), 31, "0516080001234567"),
            (Vest.CreateGetRegionPerception(340), 31, "031689000154"),
            (Vest.CreateSetRegionPerception(325, 100), 31, "0516090001450064"),
            (Vest.CreateGetScalar(Vest.GetTransient), 31, "03168A000000"),
            (Vest.CreateSetScalar(Vest.SetTransient, 0x1234), 31, "05160A0000001234"),
            (Vest.CreateGetScalar(Vest.GetSignalGain), 31, "03168B000000"),
            (Vest.CreateSetScalar(Vest.SetSignalGain, 1), 31, "05160B0000000001"),
            (Vest.CreateGetBandVolume(4), 31, "01168C04"),
            (Vest.CreateSetBandVolume([0x1234, 0xABCD], 4), 31, "06160C04023412CDAB"),
            (Marci.GetHapticsMode(tx), tx, "001687"),
            (Marci.SetHapticsMode(tx, 3), tx, "01160703"),
            (Marci.GetHapticsIntensity(tx), tx, "0016A5"),
            (Marci.SetHapticsIntensity(tx, true, 80), tx, "0216250150"),
            (Marci.GetHapticsScalar(tx, 0x88, 0xABCD), tx, "03168800ABCD"),
            (Marci.SetHapticsScalar(tx, 0x08, 0xABCD, 0x0123), tx, "051608000123ABCD"),
        };
        foreach (var (report, transaction, tuple) in reports)
            Check(report.SequenceEqual(Feature(transaction, tuple, 0)), $"feature {tuple}");
        Check(Avnera.ParseHapticsControl(Feature(tx, "04048201CDAB00"), get) == new RazerHapticsControlState(true, 0xABCD), "Avnera read LE");
        Reject<InvalidOperationException>(() => Avnera.ParseHapticsControl(Feature(1, "03048201CDAB"), get), "Avnera transaction");
        Reject<InvalidOperationException>(() => Avnera.ParseHapticsControl(Feature(tx, "02048201CD"), get), "Avnera length");
        Reject<ArgumentOutOfRangeException>(() => Avnera.CreateSetHapticsControlRequest(tx, false, 65536), "Avnera strength");
        Check(Vest.ReadMode(Feature(tx, "01168703")) == 3 && Vest.ReadIntensity(Feature(tx, "0216A5014F")) == (true, 79), "shared mode and intensity");
        Check(Vest.ReadBigEndianScalar(Feature(tx, "0516880001234567")) == 0x4567, "scalar BE");
        Check(Vest.ReadBandVolumes(Feature(tx, "06168C04021234ABCD")).SequenceEqual(new[] { 0x1234, 0xABCD }), "band reply BE");
        Reject<InvalidDataException>(() => Vest.ReadIntensity(Feature(tx, "0116A501")), "short intensity");
        Reject<InvalidDataException>(() => Vest.ReadBandVolumes(Feature(tx, "04168C04021234")), "short bands");
        Reject<ArgumentOutOfRangeException>(() => Vest.CreateSetBandVolume(new int[26]), "band count");
        Reject<ArgumentOutOfRangeException>(() => Vest.CreateSetRegionPerception(340, 101), "region value");
        Reject<ArgumentOutOfRangeException>(() => Vest.CreatePreviewFrame(341), "region id");
        Check(Vest.PreviewCommand == 14 && Vest.GetEqualization == 0x8D && Vest.SetEqualization == 0x0D, "accessory command IDs");
        foreach (var (id, prefix) in new (int, string)[]
        {
            (340, "013DFFFFFFCFFFFFFE400000020000001000000080000000"),
            (325, "013D000000080000007FFFFFF3FFFFFF9000000080000000"),
            (126, "013D00000008000000400000020000001FFFFFFC80000000"),
            (226, "013D000000080000004000000200000010000000FFFFFF1C"),
        })
        {
            var frame = Vest.CreatePreviewFrame(id);
            Check(frame.SequenceEqual(Padded(prefix, 51)), $"preview {id}");
            frame[0] = 0;
            Check(Vest.CreatePreviewFrame(id)[0] == 1, "independent preview");
        }

        Check(Sensa.NextTransaction(0) == 1 && Sensa.NextTransaction(254) == 255 && Sensa.NextTransaction(255) == 1, "Sensa wrap");
        Check(Sensa.CreateGetMode(tx).SequenceEqual(Padded("020400AC87")), "Sensa mode read");
        Check(Sensa.CreateSetMode(tx, 3).SequenceEqual(Padded("020500AC0703")), "Sensa mode write");
        Check(Sensa.ReadMode(Padded("010500AC8703")) == 3 && Sensa.MatchesSetMode(Padded("010500AC0703"), tx, 3) &&
            !Sensa.MatchesSetMode(Padded("010500AC0703"), tx, 2), "Sensa mode echo");
        Check(Sensa.CreateSetGain(tx, 2, 0xABCD, 0x1234).SequenceEqual(Padded("020900AC0802CDAB3412")), "Sensa gain LE");
        var gain = Padded("010900AC0802CDAB3412");
        Check(Sensa.ReadGain(gain) == (2, 0xABCD, 0x1234) && !Sensa.IsGainResponse(gain, 0) &&
            !Sensa.IsGainResponse(gain.AsSpan(0, 9), tx), "Sensa gain echo");
        Check(Sensa.CreateStream(tx, [1, 2, 3]).SequenceEqual(Padded("020700AC0E010203")), "Sensa stream");
        Check(Sensa.CreateStream(tx, new byte[59])[1] == 63, "maximum Sensa stream");
        Reject<ArgumentOutOfRangeException>(() => Sensa.CreateStream(tx, new byte[60]), "Sensa stream length");

        var wired = Padded("02006000000025165F008B00");
        wired[45] = 0x75;
        var dongle = Padded("02006000000025165F808A010164");
        dongle[45] = 0x10;
        Check(Billie.CreateGetIntensity(false).SequenceEqual(wired) && Billie.CreateSetIntensity(true, 100, true).SequenceEqual(dongle), "Billie checksum and direction");
        var reply = Padded("02026000000025165F008B01000157");
        Check(Billie.TryRead(reply, 0x8B, out var status, out var data) && status == 2 && data.Length == 26 &&
            Billie.IsAcknowledged(data) && Billie.ReadIntensity(data) == new RazerHapticsControlState(true, 87), "Billie intensity");
        Check(!Billie.TryRead(reply, 0x8A, out _, out _) && !Billie.IsAcknowledged([0x8B, 0]), "Billie command and ACK");
        Reject<InvalidDataException>(() => Billie.ReadIntensity([0x8B, 1, 0, 1]), "Billie length");

        static byte[] Feature(byte transaction, string tuple, byte status = 2)
        {
            var report = new byte[91];
            report[1] = status;
            report[2] = transaction;
            Convert.FromHexString(tuple).CopyTo(report, 6);
            foreach (var value in report.AsSpan(3, 86)) report[89] ^= value;
            return report;
        }

        static byte[] Padded(string text, int length = 64)
        {
            var data = new byte[length];
            Convert.FromHexString(text).CopyTo(data, 0);
            return data;
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException($"Haptics wire QA failed: {label}.");
        }

        static void Reject<T>(Action action, string label) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Haptics wire QA accepted {label}.");
        }
    }
}
#endif
