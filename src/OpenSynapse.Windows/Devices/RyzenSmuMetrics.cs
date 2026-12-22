using System.Runtime.InteropServices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.Devices;

// Byte offsets from RyzenAdj lib/api.c get_socket_power and get_core_{volt,temp,clk}.
// Match both the PawnIO code name and the firmware table revision, never the PID alone.
internal readonly record struct RyzenSmuMetrics(int Watts, int Volts, int CoreCount)
{
    internal static RyzenSmuMetrics? For(ulong family, ulong version) => (family, version) switch
    {
        (1 or 22, >= 0x370000 and <= 0x370004) => new(0x98, 0x320, 8),
        (1 or 22, 0x370005) => new(0x98, 0x33C, 8),
        (13, >= 0x400001 and <= 0x400003) => new(0x98, 0, 0),
        (13, 0x400004 or 0x400005) => new(0x98, 0x340, 8),
        (10, 0x450004 or 0x450005) => new(0, 0, 0),
        (23 or 24 or 30, >= 0x4C0003 and <= 0x4C0009) => new(0, 0, 0),
        (31, 0x5D0008 or 0x5D0009 or 0x5D000B) => new(0xD0, 0xA08, 12),
        (32, 0x64020C) => new(0, 0xBD0, 16),
        _ => null,
    };

    // Older layouts place two other arrays between core temperatures and frequencies.
    private int Clocks => Volts + (CoreCount == 8 ? 0x80 : CoreCount * 8);
    internal int Words => Math.Max(3, (Math.Max(Watts + 4, Clocks + CoreCount * 4) + 7) / 8);

    internal void Decode(ReadOnlySpan<ulong> table, CpuSensorData result)
    {
        if (table.Length < Words) return;
        var values = MemoryMarshal.Cast<ulong, float>(table);
        if (Watts != 0 && values[Watts / 4] is >= .1f and <= 500 and var power)
            result.PackageWatts = power;
        // Fast PPT VALUE (0x0C) is not the package sensor or the configured LIMIT (0x08).
        if (Watts == 0 && values[2] is >= 1 and <= 500 && values[3] is >= .1f and <= 500)
            result.FastPptWatts = values[3];
        for (var i = 0; i < CoreCount; ++i)
        {
            var volts = values[Volts / 4 + i];
            var ghz = values[Clocks / 4 + i];
            if (volts is >= .1f and <= 2)
                result.MaxCoreVolts = Math.Max(result.MaxCoreVolts ?? 0, volts);
            if (ghz is > 0 and <= 10 && Math.Round(ghz * 1000) >= 1)
                result.MaxClockMhz = Math.Max(result.MaxClockMhz ?? 0, (int)Math.Round(ghz * 1000));
            // Disabled Strix cores can still report temperature, but have neither voltage nor clock.
            if (volts == 0 && ghz == 0) continue;
            if (values[Volts / 4 + CoreCount + i] is >= 1 and <= 125 and var temperature)
                result.HottestCoreCelsius = Math.Max(result.HottestCoreCelsius ?? 0, temperature);
        }
    }
}
