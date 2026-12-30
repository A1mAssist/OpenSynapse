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
        try { RazerGipHeadsetProtocol.Commands(0x0A68); }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Unknown product resolved to a GIP dialect.");
    }
}
#endif
