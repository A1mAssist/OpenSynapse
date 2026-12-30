#if DEBUG
using System.Threading.Tasks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Shark = OpenSynapse.Windows.Protocols.BlackSharkV3ProProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyBlackSharkWireData()
    {
        static void Check(bool valid, string label)
        {
            if (!valid) throw new InvalidOperationException("BlackShark: " + label);
        }
        static void Golden(byte[] report, string hex)
        {
            var expected = new byte[64];
            Convert.FromHexString(hex).CopyTo(expected, 0);
            for (var i = 0; i < 62; i++) expected[62] ^= expected[i];
            Check(report.AsSpan().SequenceEqual(expected) && Shark.HasValidCrc(report), hex);
        }
        static void Reject<T>(Action operation) where T : Exception
        {
            try { operation(); }
            catch (T) { return; }
            throw new InvalidOperationException($"BlackShark expected {typeof(T).Name}");
        }

        foreach (ushort pid in new ushort[] { 0x0576, 0x0577, 0x101B, 0x101C })
        {
            var wired = pid is 0x0576 or 0x101C;
            Check(BlackSharkHeadsetService.IsBlackSharkControlInterface(pid, null, 0xFF14, 1, 64) &&
                Shark.SupportsMicEq(pid) && Shark.SupportsSpeakerEq(pid) && Shark.IsWiredProductId(pid) == wired &&
                Shark.SupportsHyperSpeedMode(pid) != wired, $"PID {pid:X4}");
        }
        Check(BlackSharkHeadsetConnection.ProfileProductId(0x0577) == 0x0576 &&
            BlackSharkHeadsetConnection.ProfileProductId(0x101B) == 0x101C && BlackSharkWire.Receiver(0x101C) == 0x101B &&
            BlackSharkHeadsetConnection.ProfileProductId(0x0565) == 0x0565, "stable profile pairs");
        Check(BlackSharkHeadsetService.IsBlackSharkControlInterface(0xFFFF, "BlackShark V3 Pro", 0xFF13, 1, 64) &&
            !Shark.SupportsMicEq(0xFFFF) && !BlackSharkHeadsetService.IsBlackSharkControlInterface(0x0577, null, 0xFF14, 1, 63),
            "name fallback and minimum output size");
        foreach (ushort pid in new ushort[] { 0x0565, 0x056E, 0x0579, 0x057C })
            Check(!BlackSharkHeadsetService.IsBlackSharkControlInterface(pid, "BlackShark V3 Pro", 0xFF14, 1, 64) &&
                !Shark.SupportsSpeakerEq(pid), $"sibling exclusion {pid:X4}");

        Golden(Shark.CreateConnect(), "02006000000004000000020000");
        Golden(Shark.CreateGetWirelessConnectionStatus(), "02006000000004000000200000");
        Golden(Shark.CreateGetBattery(), "02006000000004000080210000");
        Golden(Shark.CreateGetCharging(false), "020060000000040000002A0000");
        Golden(Shark.CreateSetSidetone(15), "020060000000050000809900010F");
        Golden(Shark.CreateSetAnc(BlackSharkAncMode.Anc, 10), "020060000000060000809200020104");
        Golden(Shark.CreateSetAnc(BlackSharkAncMode.Ambient, 9, false), "020060000000060000009200025001");
        Golden(Shark.CreateSetGameChat(20), "02006000000005000080E4000114");
        Golden(Shark.CreateSetHyperSpeedMode(BlackSharkHyperSpeedMode.UltraLowLatency), "02006000000005000080DF000101");
        Golden(Shark.CreateGetDeviceMode(), "020060000000010084");
        Golden(Shark.CreateSetDeviceMode(3), "0200600000000200040003");
        Golden(Shark.Create(0xE4, 1, true, 20), "02006000000005000080E4000114");
        Reject<ArgumentOutOfRangeException>(() => Shark.CreateSetGameChat(21));
        Reject<ArgumentOutOfRangeException>(() => Shark.CreateSetSidetone(16));
        Reject<ArgumentOutOfRangeException>(() => Shark.CreateSetMicEqPreset(0));
        Reject<InvalidDataException>(() => Shark.ReadHyperSpeedMode([2]));
        Reject<InvalidDataException>(() => Shark.ReadMicEqBands([0x8D, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Check(Shark.GetNativeMicPresetLevels(34) is [5, 4, 3, 1, -1, 0, 2, 3, 4, 4] &&
            Shark.GetNativeMicPresetLevels(255).Length == 0, "microphone presets");

        var mode = Shark.CreateGetDeviceMode();
        var reply = mode.ToArray();
        reply[1] = 2;
        reply[10] = 3;
        Check(Shark.TryReadDeviceModeFor(mode, reply, out var wiredMode) && wiredMode == 3, "wired mode");
        reply[10] = 1;
        reply[12] = 3;
        Check(Shark.TryReadDeviceModeFor(mode, reply, out var dongleMode) && dongleMode == 3, "dongle mode");
        reply[8] ^= 1;
        Check(!Shark.TryReadDeviceModeFor(mode, reply, out _), "incorrect mode echo");

        var order = BlackSharkWire.Encode("eq-order", true, [3]);
        Golden(order, "0200600000000500008060000103");
        reply = order.ToArray();
        reply[1] = 2;
        reply[11] = 1;
        reply[12] = 0;
        reply[13] = 0xFF;
        Check(!Shark.HasValidCrc(reply) && Shark.TryReadResponseFor(order, reply, out var empty) &&
            empty.Arguments.Length == 6, "empty slot and firmware omission of length / CRC");
        reply[13] = 4;
        Check(!Shark.TryReadResponseFor(order, reply, out _), "unrelated slot");
        reply[1] = 3;
        Check(Shark.TryReadResponseFor(order, reply, out _), "busy status without slot echo");
        reply[2]++;
        Check(!Shark.TryReadResponseFor(order, reply, out _) && !Shark.TryParseResponse(reply.AsSpan(0, 63), out _),
            "wrong transaction and truncation");
        reply[10] = 0x13;
        Check(!Shark.TryParseResponse(reply, out _), "reject unrelated Valkyrie commands");

        // The existing QA transport speaks raw bytes and has no hardware handle.
        Task.Run(async () =>
        {
            var io = new BlackSharkEqQaTransport();
            var connection = new BlackSharkHeadsetConnection("qa", 0x0577, "BlackShark V3 Pro", true, 64);
            await using var service = new BlackSharkHeadsetService(connection, io);
            var state = await service.ReadStateAsync();
            Check(state.BatteryPercent == 77 && state.AncMode == BlackSharkAncMode.Off && state.MicEqPreset == 34 &&
                state.HyperSpeedMode == BlackSharkHyperSpeedMode.Range &&
                io.Writes.Count == 0, "read-only discovery");
            var output = await service.ApplySpeakerEqAsync(new BlackSharkEqualizerSettings
            {
                Curves = { [0] = new([-5, 0, 0, 0, 0, 0, 0, 0, 0, 6], true) },
            }, default);
            Check(output.Slots is [{ Position: 0, Active: true, Custom: true }, { Position: 3 }, { Position: 8 }] &&
                io.Writes.Count == 4, "sparse speaker slots / batch readback");
            Golden(io.Writes[0], "02006000000005000080E1000101");
            Golden(io.Writes[1], "0200600000000F00008095000B0085000000000000000006");
            Golden(io.Writes[2], "0200600000000A000080E00006000001010001");
            Golden(io.Writes[3], "02006000000005000080E1000102");
            var mic = await service.SetMicEqualizerAsync(new BlackSharkMicEqualizerSettings
            {
                Preset = 255, Levels = [-12, -1, 0, 1, 2, 3, 4, 5, 6, 12],
            });
            Check(mic.Preset == 255 && mic.Levels is [-12, -1, 0, 1, 2, 3, 4, 5, 6, 12], "microphone EQ readback");
            Golden(io.Writes[4], "02006000000005000080960001FF");
            Golden(io.Writes[5], "0200600000000E00008097000A8C81000102030405060C");
            io.DropNextHyperSpeed = true;
            var failed = false;
            try { await service.SetHyperSpeedModeAsync(BlackSharkHyperSpeedMode.UltraLowLatency); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed && io.HyperSpeedMode == 0 && io.Writes.Count == 8, "failed readback restores HyperSpeed");
            Golden(io.Writes[7], "02006000000005000080DF000100");
        }).GetAwaiter().GetResult();
    }
}
#endif
