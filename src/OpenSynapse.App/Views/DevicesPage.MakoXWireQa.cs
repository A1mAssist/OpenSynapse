#if DEBUG
using System.Threading;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Light = OpenSynapse.Windows.Devices.RazerMakoXChromaService;
using Power = OpenSynapse.Windows.Devices.RazerMakoXPowerService;
using Wire = OpenSynapse.Windows.Protocols.RazerMakoXProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyMakoXWireData()
    {
        static void Golden(byte[] report, string hex)
        {
            var expected = new byte[64];
            Convert.FromHexString("070001000000" + hex).CopyTo(expected, 0);
            foreach (var value in expected.AsSpan(3, 59)) expected[62] ^= value;
            Check(report.SequenceEqual(expected), $"Jolie T3 report: {hex}");
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Mako X expected {typeof(T).Name}");
        }

        var brightness = Wire.GetBrightness();
        var effect = Wire.GetEffect();
        Golden(brightness.Report, "030F84000000");
        Golden(effect.Report, "020F820000");
        Golden(Wire.SetBrightness(50), "030F0400007F");
        Golden(Wire.SetBrightness(101), "030F040000FF");
        Golden(Wire.SetEffect(RazerChromaEffect.Off, []), "060F02000000000000");
        Golden(Wire.SetEffect(RazerChromaEffect.Static, [1, 2, 3]), "090F02000001000001010203");
        Golden(Wire.SetEffect(RazerChromaEffect.Breathing, [1, 2, 3]), "090F02000002010001010203");
        Golden(Wire.SetEffect(RazerChromaEffect.Breathing, [1, 2, 3, 4, 5, 6]), "0C0F02000002020002010203040506");
        Golden(Wire.SetEffect(RazerChromaEffect.Spectrum, []), "060F02000003000000");
        Golden(Wire.SetEffect(RazerChromaEffect.Wave, []), "060F02000004012800");
        Golden(Wire.SetEffect(RazerChromaEffect.Wave, [], 2, 10), "060F02000004020A00");
        Golden(Wire.SetEffect(RazerChromaEffect.CustomFrame, []), "060F02000008000000");
        var triples = Enumerable.Range(1, 30).Select(i => (byte)i).ToArray();
        var frame = Wire.SetFrame(triples);
        Golden(frame, "230F030000000009" + Convert.ToHexString(triples));
        Check(Light.LedCount == 10 && Wire.LedCount == 10 && Wire.ReadBrightness([128]) == 51, "Jolie strip and ceiling");
        Reject<ArgumentException>(() => Light.CreateFramePayload(triples[..27]));
        Reject<ArgumentException>(() => Wire.SetFrame(new byte[33]));
        Reject<ArgumentException>(() => Wire.SetEffect(RazerChromaEffect.Static, [1, 2]));
        Reject<ArgumentOutOfRangeException>(() => Wire.SetEffect(RazerChromaEffect.Static, new byte[48]));
        Reject<InvalidDataException>(() => Wire.ReadBrightness([]));
        foreach (var id in Enumerable.Range(0, 256).Select(i => (byte)i))
        {
            var admitted = id is 0 or 1 or 2 or 3 or 4 or 8;
            var mode = (RazerChromaEffect)id;
            Check(Light.IsFirmwareEffect(mode) == admitted && Light.FromFirmwareEffectId(id) == (admitted ? mode : null),
                $"05AD firmware effect admission: {id}");
        }
        foreach (var mode in new[] { RazerChromaEffect.Starlight, RazerChromaEffect.AudioMeter, RazerChromaEffect.Fire, RazerChromaEffect.Wheel })
        {
            Reject<ArgumentOutOfRangeException>(() => Wire.SetEffect(mode, []));
            Reject<ArgumentOutOfRangeException>(() => Light.CreateEffectPayload(mode, [], 1, 40));
        }
        Check(Wire.ReadEffect([7, 0, 0, 0]).Effect is null && Wire.ReadEffect([1, 0, 0]).Effect is null,
            "Jolie ignores unknown and short effect readback");

        var sleep = Wire.GetAutoSleep();
        var time = Wire.GetSleepTime();
        Golden(sleep.Report, "01078800");
        Golden(time.Report, "0207830000");
        Golden(Power.CreateAutoSleep(true), "0207080001");
        Golden(Power.CreateAutoSleep(false), "0207080000");
        Golden(Power.CreateSleepTime(15), "0207030384");
        Golden(Power.CreateSleepTime(-1), "0207030000");
        Golden(Power.CreateSleepTime(1200), "020703FFFF");
        Check(Power.ParseState([0], [255, 255]) == new RazerMakoXPowerState(false, 60), "Jolie max sleep readback");
        Reject<InvalidDataException>(() => Power.ParseState([], [0, 0]));
        Reject<InvalidDataException>(() => Power.ParseState([1], [0]));

        var io = new MakoXQaIo();
        var transport = new HidFeatureSession(Wire.Route, io);
        byte[] Reply(Wire.Query query, byte[] payload)
        {
            io.Payload = payload;
            return transport.QueryAsync(query.Report, query.Header, CancellationToken.None).GetAwaiter().GetResult()!;
        }
        try
        {
            Check(Wire.ReadBrightness(Reply(brightness, [0, 0, 127])) == 50 && io.Request[2] == 0x61, "Jolie mask and echo");
            var parsed = Wire.ReadEffect(Reply(effect, [0, 0, 2, 1, 0, 2, 7, 8, 9, 10]));
            Check(parsed.Effect == RazerChromaEffect.Breathing && parsed.Colors is [7, 8, 9], "clip to complete RGB triples");
            Check(Power.ParseState(Reply(sleep, [0, 1]), Reply(time, [3, 132])) == new RazerMakoXPowerState(true, 15),
                "Jolie power getter headers and big-endian seconds");
            Reject<InvalidDataException>(() => Reply(effect, [1, 0, 0, 0, 0, 0]));
            transport.SendAsync(frame, CancellationToken.None).GetAwaiter().GetResult();
            Check(io.Request[2] == 0x66 && io.Reads == 5, "frame advances transaction without ACK");
            io.Status = [0, 1, 4, 2];
            transport.SendAsync(Power.CreateAutoSleep(true), default).GetAwaiter().GetResult();
            Check(io is { Sends: 7, Reads: 9 }, "setter retries only the reads until an ACK arrives");
            io.Status = [5];
            Reject<InvalidOperationException>(() => transport.SendAsync(Wire.SetBrightness(7), default).GetAwaiter().GetResult());
            Check(io is { Sends: 8, Reads: 10 }, "terminal status is not retried");
            io.Status = new byte[10];
            Reject<InvalidOperationException>(() => Reply(effect, []));
            Check(io is { Sends: 9, Reads: 20 }, "required ACK exhausts ten polls without resending");
        }
        finally { transport.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private sealed class MakoXQaIo : IHidFeatureChannel
    {
        internal byte[] Request = [], Payload = [];
        internal byte[] Status = [];
        internal int Sends, Reads;
        public void Send(byte[] report) { Sends++; Request = report; }
        public byte[] Read()
        {
            Reads++;
            var reply = Request.ToArray();
            reply[1] = Status.Length == 0 ? (byte)2 : Status[0];
            if (Status.Length != 0) Status = Status[1..];
            reply[6] = (byte)Payload.Length;
            Payload.CopyTo(reply, 9);
            return reply;
        }
        public void Dispose() { }
    }
}
#endif
