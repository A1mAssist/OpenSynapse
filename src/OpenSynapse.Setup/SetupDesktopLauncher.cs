using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSynapse.Setup;

internal static class SetupDesktopLauncher
{
    internal static void Start(string app)
    {
        if (!File.Exists(app)) throw new FileNotFoundException("未找到已安装的程序文件。", app);
        using var token = OpenDesktopToken();
        if (!GetTokenInformation(token, 20, out var elevated, sizeof(int), out _))
            throw Failure("GetTokenInformation(elevation)");
        if (!GetTokenInformation(token, 12, out var session, sizeof(int), out _))
            throw Failure("GetTokenInformation(session)");
        using var self = Process.GetCurrentProcess();
        if (elevated != 0 || session == 0 || session != self.SessionId)
            throw new InvalidOperationException("无法以当前登录用户的普通权限启动应用。");
        if (!CreateEnvironmentBlock(out var environment, token, false))
            throw Failure("CreateEnvironmentBlock");
        try
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            // Use the shell's user and environment, not the elevated installer's account.
            if (!CreateProcessWithTokenW(token, 0, app, new StringBuilder("\"" + app + "\""),
                0x400, environment, Path.GetDirectoryName(app), ref startup, out var process))
            {
                var error = Failure("CreateProcessWithTokenW");
                if (error.NativeErrorCode != 1314) throw error;
                if (!CreateProcessAsUserW(token, app, new StringBuilder("\"" + app + "\""), IntPtr.Zero, IntPtr.Zero,
                    false, 0x400, environment, Path.GetDirectoryName(app), ref startup, out process))
                    throw Failure("CreateProcessAsUserW");
            }
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }
        finally { DestroyEnvironmentBlock(environment); }
    }

    internal static SafeAccessTokenHandle OpenDesktopToken()
    {
        var window = GetShellWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var processId) == 0)
            throw new InvalidOperationException("当前没有可用的登录桌面。");
        using var process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) throw Failure("OpenProcess(shell)");
        if (!OpenProcessToken(process, 0x000A, out var source)) // QUERY | DUPLICATE; do not assign the shell's own token.
            throw Failure("OpenProcessToken(shell)");
        using (source)
        {
            if (!DuplicateTokenEx(source, 0x02000000, IntPtr.Zero, 2, 1, out var token)) // MAXIMUM_ALLOWED, SecurityImpersonation, TokenPrimary
                throw Failure("DuplicateTokenEx(shell)");
            return token;
        }
    }

    private static Win32Exception Failure(string stage)
    {
        var error = Marshal.GetLastWin32Error();
        return new Win32Exception(error, stage + "：" + new Win32Exception(error).Message);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string Reserved, Desktop, Title;
        internal int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal short ShowWindow, ReservedSize;
        internal IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal int ProcessId, ThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle source, uint access, IntPtr attributes,
        int impersonationLevel, int type, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int length, out int required);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, SafeAccessTokenHandle token, bool inherit);

    [DllImport("userenv.dll")]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateProcessWithTokenW(SafeAccessTokenHandle token, uint logonFlags, string application,
        StringBuilder commandLine, uint creationFlags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string application, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment,
        string directory, ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
