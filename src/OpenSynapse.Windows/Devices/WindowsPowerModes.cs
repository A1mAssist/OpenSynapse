using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Windows.Devices;

public readonly record struct WindowsPowerModeSnapshot(bool OnAc, WindowsPowerMode Selected, WindowsPowerMode? Effective);

public static class WindowsPowerModes
{
    private static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");
    public static bool IsSupported { get; } = CheckSupport();

    private static bool CheckSupport()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || !NativeLibrary.TryLoad("powrprof.dll", out var library)) return false;
        try
        {
            return new[] { "PowerGetUserConfiguredACPowerMode", "PowerGetUserConfiguredDCPowerMode",
                "PowerSetUserConfiguredACPowerMode", "PowerSetUserConfiguredDCPowerMode" }
                .All(name => NativeLibrary.TryGetExport(library, name, out _));
        }
        finally { NativeLibrary.Free(library); }
    }

    public static WindowsPowerModeSnapshot Read()
    {
        if (!IsSupported) throw new NotSupportedException("Windows power mode APIs are unavailable.");
        var onAc = IsOnAc();
        Guid selected;
        var error = onAc ? PowerGetUserConfiguredACPowerMode(out selected) : PowerGetUserConfiguredDCPowerMode(out selected);
        if (error != 0) throw new Win32Exception((int)error);
        var mode = FromGuid(selected) ?? throw new NotSupportedException($"Unsupported Windows power mode: {selected}.");
        WindowsPowerMode? effective = null;
        if (PowerGetEffectiveOverlayScheme(out var effectiveGuid) == 0) effective = FromGuid(effectiveGuid);
        return new(onAc, mode, effective);
    }

    public static WindowsPowerModeSnapshot Set(WindowsPowerMode mode, bool onAc)
    {
        if (!IsSupported) throw new NotSupportedException("Windows power mode APIs are unavailable.");
        if (IsOnAc() != onAc) throw new InvalidOperationException("The power source changed. Try again.");
        var guid = mode switch
        {
            WindowsPowerMode.BestEfficiency => Efficiency,
            WindowsPowerMode.Balanced => Guid.Empty,
            WindowsPowerMode.BestPerformance => Performance,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        var error = onAc ? PowerSetUserConfiguredACPowerMode(ref guid) : PowerSetUserConfiguredDCPowerMode(ref guid);
        if (error != 0) throw new Win32Exception((int)error);
        var actual = Read();
        if (actual.OnAc != onAc || actual.Selected != mode)
            throw new InvalidOperationException("Windows did not retain the requested power mode.");
        return actual;
    }

    private static WindowsPowerMode? FromGuid(Guid guid) => guid == Guid.Empty ? WindowsPowerMode.Balanced
        : guid == Efficiency ? WindowsPowerMode.BestEfficiency : guid == Performance ? WindowsPowerMode.BestPerformance : null;

    private static bool IsOnAc()
    {
        if (!GetSystemPowerStatus(out var status)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return status.AcLineStatus switch { 0 => false, 1 => true, _ => throw new InvalidOperationException("The power source is unknown.") };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
    [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);
    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
}
