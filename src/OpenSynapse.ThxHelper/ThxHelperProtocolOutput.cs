using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Audio;

/// <summary>
/// Vendor THX and Seiren DLLs log to stdout, which is the helper protocol pipe.
/// Keep a private duplicate for protocol replies and point native stdout at NUL
/// before any native component is loaded.
/// </summary>
internal static class ThxHelperProtocolOutput
{
    private const int StdOutputHandle = -11;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint DuplicateSameAccess = 0x00000002;
    private const int InvalidHandleValue = -1;

    internal static StreamWriter Open()
    {
        var stdout = GetStdHandle(StdOutputHandle);
        if (stdout == nint.Zero || stdout == new nint(InvalidHandleValue) ||
            !DuplicateHandle(GetCurrentProcess(), stdout, GetCurrentProcess(), out var protocol, 0,
                false, DuplicateSameAccess))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "The THX helper protocol stream could not be duplicated.");
        }

        var stream = new FileStream(
            new SafeFileHandle(protocol, ownsHandle: true),
            FileAccess.Write,
            bufferSize: 4096,
            isAsync: false);
        try
        {
            IsolateNativeOutput();
            return new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: false)
            {
                AutoFlush = true,
            };
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void IsolateNativeOutput()
    {
        var nul = CreateFileW(
            "NUL",
            GenericWrite,
            FileShareReadWrite,
            nint.Zero,
            OpenExisting,
            0,
            nint.Zero);
        if (nul == nint.Zero || nul == new nint(InvalidHandleValue))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "The THX helper could not redirect native diagnostics.");
        }

        var fd = _open_osfhandle(nul, 0);
        if (fd < 0)
        {
            CloseHandle(nul);
            throw new IOException("The THX helper could not redirect native diagnostics.");
        }

        try
        {
            if (_dup2(fd, 1) != 0)
            {
                throw new IOException("The THX helper could not redirect native diagnostics.");
            }
        }
        finally
        {
            if (fd != 1)
            {
                _close(fd);
            }
        }

        var redirected = _get_osfhandle(1);
        if (redirected == nint.Zero || redirected == new nint(InvalidHandleValue) ||
            !SetStdHandle(StdOutputHandle, redirected))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "The THX helper could not isolate native diagnostics.");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(
        nint sourceProcess,
        nint sourceHandle,
        nint targetProcess,
        out nint targetHandle,
        uint desiredAccess,
        bool inheritHandle,
        uint options);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int handle, nint value);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string name,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int _open_osfhandle(nint osHandle, int flags);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int _dup2(int source, int target);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint _get_osfhandle(int fd);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int _close(int fd);
}
