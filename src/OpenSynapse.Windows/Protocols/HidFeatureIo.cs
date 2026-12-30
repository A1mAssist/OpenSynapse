using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Protocols;

// The session owns the handle, endpoint gate and timeout. Capture errors on the calling I/O thread.
internal static class HidFeatureIo
{
    internal static SafeFileHandle OpenReadWrite(string path, string failure)
    {
        var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error, failure);
    }

    internal static (bool Success, int Error) Transfer(SafeFileHandle handle, byte[] report, bool write)
    {
        var success = write ? HidD_SetFeature(handle, report, report.Length) : HidD_GetFeature(handle, report, report.Length);
        return (success, Marshal.GetLastWin32Error());
    }

    internal static void Write(SafeFileHandle handle, byte[] report, string? failure = null)
    {
        if (Transfer(handle, report, write: true) is (false, var error))
            throw failure is null ? new Win32Exception(error) : new Win32Exception(error, failure);
    }

    internal static byte[] Read(SafeFileHandle handle, int length, byte reportId, string? failure = null)
    {
        var report = new byte[length];
        report[0] = reportId;
        if (Transfer(handle, report, write: false) is (false, var error))
            throw failure is null ? new Win32Exception(error) : new Win32Exception(error, failure);
        return report;
    }

    internal static byte[] ReadSized(SafeFileHandle handle, int capacity, byte reportId, CancellationToken cancellationToken)
    {
        var response = new byte[capacity];
        response[0] = reportId;
        // hidclass.h: HID_OUT_CTL_CODE(100). Unlike HidD_GetFeature, this reports the actual length.
        const uint ioctlHidGetFeature = 0x000B0192;
        if (!DeviceIoControl(handle, ioctlHidGetFeature, response, response.Length,
                response, response.Length, out var length, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "feature.read");
        cancellationToken.ThrowIfCancellationRequested();
        if (length < 0 || length > response.Length) throw new InvalidDataException("feature.length");
        return length == response.Length ? response : response[..length];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    // hidsdi.h returns BOOLEAN (one byte), not the four-byte Win32 BOOL.
    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] report, int length);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] report, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength,
        [In, Out] byte[] output, int outputLength, out int length, IntPtr overlapped);
}
