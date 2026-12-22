using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// AMD APUs report the package temperature in SMN 0x00059800 (THM_TCON_CUR_TMP).
/// THM_TCON_CUR_TMP uses 1/8 C steps; the range and Tj selector determine the offset.
/// </summary>
public static class RyzenSmuTemperature
{
    private const ulong ThermalControlRegister = 0x00059800;
    internal static double DecodeTemperature(ulong raw)
    {
        const ulong range = 1UL << 19, tjSelect = 3UL << 16;
        var offset = (raw & range) != 0 || (raw & tjSelect) == tjSelect ? 49 : 0;
        return ((raw >> 21) & 0x7FF) / 8.0 - offset;
    }

    public static bool TryRead(out double celsius, out string? error) =>
        TryRead(null, out celsius, out error);

    internal static bool TryRead(CpuSensorData? metrics, out double celsius, out string? error)
    {
        celsius = 0;
        // PawnIO requires exclusive access to the indexed PCI registers during a transfer.
        try
        {
            using var pci = new Mutex(false, @"Global\Access_PCI");
            try
            {
                if (!pci.WaitOne(50))
                {
                    error = "The PCI bus is busy.";
                    return false;
                }
            }
            catch (AbandonedMutexException) { } // We now own it.
            try { return ReadLocked(metrics, out celsius, out error); }
            finally { pci.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool ReadLocked(CpuSensorData? metrics, out double celsius, out string? error)
    {
        celsius = 0;
        var availability = RyzenSmuSession.TryOpen(out var session, out error);
        if (availability != CpuPowerLimitAvailability.Available || session is null)
        {
            return false;
        }

        using (session)
        {
            if (metrics != null && RyzenSmuMetrics.For(session.CodeName, session.TableVersion) is { } layout &&
                session.TryReadSensors(layout.Words, out var table))
                layout.Decode(table, metrics);

            if (!session.TryReadRegister(ThermalControlRegister, out var raw, out error))
            {
                return false;
            }

            var tdie = DecodeTemperature(raw);
            if (tdie is < 1 or > 125)
            {
                error = $"The SMU reported an implausible temperature ({tdie:F1} C).";
                return false;
            }

            celsius = tdie;
            error = null;
            return true;
        }
    }
}
