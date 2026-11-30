using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

public sealed class WindowsActiveApplicationProvider : IActiveApplicationProvider
{
    public IReadOnlyList<string> RunningExecutablePaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NativeMethods.EnumWindows((window, _) =>
        {
            if (NativeMethods.IsWindowVisible(window) &&
                NativeMethods.GetWindowTextLength(window) > 0 &&
                ResolveWindowPath(window) is { } path)
            {
                paths.Add(path);
            }
            return true;
        }, IntPtr.Zero);

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle != IntPtr.Zero && process.MainModule?.FileName is { } path)
                        paths.Add(path);
                }
                catch (Exception exception) when (exception is InvalidOperationException or
                    System.ComponentModel.Win32Exception or NotSupportedException or PlatformNotSupportedException)
                {
                }
            }
        }
        return paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public string? ExecutablePath
    {
        get
        {
            var window = NativeMethods.GetForegroundWindow();
            if (window == IntPtr.Zero)
            {
                return null;
            }

            NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (processId == 0)
            {
                return null;
            }

            var handle = NativeMethods.OpenProcess(
                NativeMethods.ProcessQueryLimitedInformation,
                false,
                processId);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var buffer = new char[1024];
                var length = (uint)buffer.Length;
                return NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref length)
                    ? new string(buffer, 0, (int)length)
                    : null;
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        internal const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true,
            EntryPoint = "GetWindowTextLengthW")]
        internal static extern int GetWindowTextLength(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(
            IntPtr process, uint flags, [Out] char[] buffer, ref uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);
    }

    private static string? ResolveWindowPath(IntPtr window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0) return null;

        var handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (handle == IntPtr.Zero) return null;

        try
        {
            var buffer = new char[1024];
            var length = (uint)buffer.Length;
            return NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref length)
                ? new string(buffer, 0, (int)length)
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}
