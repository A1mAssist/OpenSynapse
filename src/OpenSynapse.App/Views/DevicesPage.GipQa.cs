#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyGipDialectData()
    {
        (ushort Pid, RazerGipHeadsetDialect Dialect, ushort Firmware, ushort EqWrite)[] products =
        [
            (0x0A25, RazerGipHeadsetDialect.Simone, 0x0087, 0x0802),
            (0x0A27, RazerGipHeadsetDialect.Simone, 0x0087, 0x0802),
            (0x0A30, RazerGipHeadsetDialect.SimoneX, 0x0200, 0x9300),
            (0x0A32, RazerGipHeadsetDialect.SimoneX, 0x0200, 0x9300),
            (0x0A41, RazerGipHeadsetDialect.OdessaT1R, 0x0200, 0x9300),
            (0x0A4D, RazerGipHeadsetDialect.ValkyrieT1T2, 0x0200, 0),
            (0x0A50, RazerGipHeadsetDialect.ValkyrieT1T2, 0x0200, 0),
            (0x0A53, RazerGipHeadsetDialect.ValkyrieT3, 0x0087, 0x1800),
            (0x0A69, RazerGipHeadsetDialect.Protocol40, 0x0087, 0x1800),
        ];
        foreach (var (pid, dialect, firmware, eqWrite) in products)
        {
            var commands = RazerGipHeadsetProtocol.Commands(pid);
            Check(RazerGipHeadsetProtocol.IsSupported(pid) && RazerGipHeadsetProtocol.ResolveDialect(pid) == dialect &&
                commands.Firmware == firmware && commands.EqPresetWrite == eqWrite &&
                RazerGipHeadsetProtocol.SupportsEqPreset(pid) == (eqWrite != 0), $"GIP dialect {pid:X4}");
        }
        Check(RazerGipHeadsetProtocol.Commands(0x0A69).Charging == 0 &&
            !RazerGipHeadsetProtocol.IsSupported(0x0A68), "unsupported GIP commands and products");
        VerifyGipFrames();
        VerifyGipControls();
        try { RazerGipHeadsetProtocol.Commands(0x0A68); }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Unknown product resolved to a GIP dialect.");
    }

    private static void VerifyGipFrames()
    {
        (ushort Pid, ushort Command, byte[] Request, byte[] Reply, byte[] Payload, int Status, byte Busy, byte? Crc)[] cases =
        [
            (0x0A25, 0x0780, [0, 0xAA, 0, 0, 0, 2, 7, 0x80, 0, 0], [2, 0xAA, 0, 0, 0, 2, 7, 0x80, 0, 83], [0, 83], 0, 1, 0x85),
            (0x0A30, 0x2100, [0x21, 0, 0], [0x21, 1, 1, 83], [83], 1, 2, null),
            (0x0A41, 0x2100, [0x21, 0, 0], [0x21, 1, 1, 83], [83], 1, 2, null),
            (0x0A4D, 0x2100, [0x80, 0x21, 0, 0], [0x80, 0x21, 1, 1, 83], [83], 2, 2, null),
            (0x0A53, 0x1885, [7, 0, 0xAA, 0, 0, 0, 2, 0x18, 0x85, 1, 0], [7, 2, 0xAA, 0, 0, 0, 2, 0x18, 0x85, 1, 1], [1, 1], 1, 3, 0x9E),
            (0x0A69, 0x1885, [2, 0, 0xF2, 0, 0, 0, 1, 0x18, 0x85, 1], [2, 2, 0, 0, 0, 0, 2, 0x18, 0x85, 1, 1], [1, 1], 1, 1, 0x9D),
        ];
        foreach (var (pid, command, request, reply, payload, status, busy, crc) in cases)
        {
            var expected = new byte[60];
            request.CopyTo(expected, 0);
            if (crc.HasValue) expected[58] = crc.Value;
            Check(RazerGipHeadsetProtocol.CreateRead(pid, command).SequenceEqual(expected), $"GIP {pid:X4} request bytes");
            var response = new byte[60];
            reply.CopyTo(response, 0);
            Check(RazerGipHeadsetProtocol.TryReadPayload(pid, response, command, out var actual, out var retry) &&
                !retry && actual.SequenceEqual(payload), $"GIP {pid:X4} response bytes");
            response[status] = busy;
            Check(!RazerGipHeadsetProtocol.TryReadPayload(pid, response, command, out _, out retry) &&
                retry == (pid is not (0x0A30 or 0x0A41)), $"GIP {pid:X4} status rule");
            Check(!RazerGipHeadsetProtocol.TryReadPayload(pid, response, (ushort)(command ^ 0x0100), out _, out retry) &&
                !retry, $"GIP {pid:X4} rejects wrong command");
            Check(!RazerGipHeadsetProtocol.TryReadPayload(pid, response.AsSpan(0, 59), command, out _, out _), $"GIP {pid:X4} truncated frame");
        }
        byte[] ack = new byte[60];
        ack[0] = 0x80; ack[1] = 0x95; ack[2] = 1; ack[3] = 1; ack[4] = 1;
        Check(!RazerGipHeadsetProtocol.TryReadPayload(0x0A4D, ack, 0x9500, out _, out var busyAck) && busyAck, "GIP Valkyrie write busy ACK");
        ack[3] = 2; ack[4] = 0;
        Check(!RazerGipHeadsetProtocol.TryReadPayload(0x0A4D, ack, 0x9500, out _, out _), "GIP Valkyrie wrong ACK size");
        Check(RazerGipHeadsetProtocol.ReadBatteryPercent(0x0A32, [89, 83]) == 83 &&
            RazerGipHeadsetProtocol.ReadBatteryPercent(0x0A69, [83, 0]) == 83, "GIP battery payload variants");
        Check(RazerGipHeadsetProtocol.EncodeEqBand(0x0A25, 0) == 7 &&
            RazerGipHeadsetProtocol.EncodeEqBand(0x0A41, -3) == 2 &&
            RazerGipHeadsetProtocol.EncodeEqBand(0x0A69, -3) == 0x83 &&
            RazerGipHeadsetProtocol.CreateEqBandsPayload(0x0A53, new byte[10]).AsSpan(0, 2).SequenceEqual(new byte[] { 1, 1 }), "GIP EQ payload variants");
    }

    private static void VerifyGipControls()
    {
        (ushort Pid, int Count)[] cases = [(0x0A25, 6), (0x0A27, 4), (0x0A30, 2), (0x0A32, 1),
            (0x0A41, 2), (0x0A4D, 6), (0x0A50, 6), (0x0A53, 5), (0x0A69, 7)];
        foreach (var (pid, count) in cases)
        {
            var controls = RazerGipHeadsetProtocol.Controls(pid);
            Check(controls.Count == count && controls.Select(x => x.Setting).Distinct().Count() == count, $"GIP {pid:X4} control routing");
        }
        Check(!RazerGipHeadsetProtocol.Controls(0x0A53, new Version(1, 4, 9)).Any(x => x.Setting == RazerGipSetting.MicMutePrompt) &&
            RazerGipHeadsetProtocol.Controls(0x0A53, new Version(1, 5, 0)).Any(x => x.Setting == RazerGipSetting.MicMutePrompt) &&
            !RazerGipHeadsetProtocol.Controls(0x0A69, new Version(1, 3, 1)).Any(x => x.Setting == RazerGipSetting.TapSpeed), "GIP firmware gates");
        var dim = RazerGipHeadsetProtocol.Controls(0x0A25).Single(x => x.Setting == RazerGipSetting.DimLightingSeconds);
        var dimPayload = RazerGipHeadsetProtocol.WriteControl(dim, 300, [1, 0, 30, 33, 0]);
        Check(dimPayload.SequenceEqual(new byte[] { 1, 1, 44, 33, 0 }) && RazerGipHeadsetProtocol.ReadControl(dim, dimPayload) == 300,
            "GIP control write preserves selectors and stores big-endian value");
        dim.ReadPayload[0] = 0;
        Check(RazerGipHeadsetProtocol.Controls(0x0A25).Single(x => x.Setting == dim.Setting).ReadPayload[0] == 1, "GIP control data isolation");
        Check(RazerGipHeadsetProtocol.MicEqCommands(0x0A25) == (0x088B, 0x080B, 0x0887, 0x0807) &&
            RazerGipHeadsetProtocol.MicEqCommands(0x0A4D) == (0x1600, 0x9600, 0x1700, 0x9700) &&
            !RazerGipHeadsetProtocol.SupportsMicEq(0x0A32) && RazerGipHeadsetProtocol.MicEqPresets(0x0A32).Last() == 255 &&
            RazerGipHeadsetProtocol.EncodeMicEqBand(0x0A25, -3.5) == 3 &&
            RazerGipHeadsetProtocol.DecodeMicEqBand(0x0A4D, 0x83) == -3, "GIP microphone EQ wire data");
    }
}
#endif
