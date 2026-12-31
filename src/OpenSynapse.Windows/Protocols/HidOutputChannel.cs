using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Protocols;

internal interface IHidOutputChannel : IDisposable
{
    void Write(byte[] report);
    int Read(byte[] buffer);
}

// One synchronous call sequence per handle. Only Feature writes allow the compatibility access fallbacks.
internal sealed class HidOutputChannel : IHidOutputChannel
{
    private readonly SafeFileHandle _handle;
    private readonly HidOutputMethod _method;
    private readonly bool _fixedPayload;

    internal HidOutputChannel(string path, HidOutputPlan plan, bool query)
    {
        _method = plan.Method;
        _fixedPayload = plan.OptionalPrefix.HasValue;
        _handle = _method == HidOutputMethod.Control || query
            ? HidFeatureIo.OpenReadWrite(path, "Could not open the HID collection for a report exchange.")
            : OpenWriter(_method, (access, flags) =>
            {
                var handle = CreateFile(path, access, 3, IntPtr.Zero, 3, flags, IntPtr.Zero);
                return (handle, Marshal.GetLastWin32Error());
            });
    }

    internal static SafeFileHandle OpenWriter(HidOutputMethod method,
        Func<uint, uint, (SafeFileHandle Handle, int Error)> open)
    {
        const uint write = 0x40000000, readWrite = 0xC0000000, overlapped = 0x40000000;
        if (method == HidOutputMethod.Stream)
        {
            var (stream, error) = open(write, 0);
            if (!stream.IsInvalid) return stream;
            stream.Dispose();
            throw new Win32Exception(error, "Could not open the HID collection for output.");
        }
        if (method != HidOutputMethod.Feature) throw new ArgumentOutOfRangeException(nameof(method));
        var (handle, readWriteError) = open(readWrite, overlapped);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        var (writer, writeError) = open(write, 0);
        if (!writer.IsInvalid) return writer;
        writer.Dispose();
        var (shared, zeroError) = open(0, overlapped);
        if (!shared.IsInvalid) return shared;
        shared.Dispose();
        throw new Win32Exception(zeroError,
            $"Could not open the HID Feature collection: read/write Win32 {readWriteError}, " +
            $"write-only Win32 {writeError}, zero-access Win32 {zeroError}.");
    }

    public void Write(byte[] report)
    {
        if (_method == HidOutputMethod.Feature)
        {
            HidFeatureIo.Write(_handle, report);
            return;
        }
        var success = _method == HidOutputMethod.Control
            ? HidD_SetOutputReport(_handle, report, report.Length)
            : TryWriteStream(_handle, report, out var written) && written == report.Length;
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error(), "HID output report write failed.");
    }

    internal static bool TryWriteStream(SafeFileHandle handle, byte[] report, out int written) =>
        WriteFile(handle, report, report.Length, out written, IntPtr.Zero);

    internal static bool TryReadInput(SafeFileHandle handle, byte[] report) =>
        HidD_GetInputReport(handle, report, report.Length);

    public int Read(byte[] buffer)
    {
        if (_method == HidOutputMethod.Control)
            return TryReadInput(_handle, buffer) ? buffer.Length : 0;
        // Fixed payloads validate all successful lengths, including zero, during normalization.
        if (!ReadFile(_handle, buffer, buffer.Length, out var read, IntPtr.Zero) || read == 0 && !_fixedPayload)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "HID input report read failed.");
        return read;
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle handle, byte[] report, int length, out int written, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle handle, [Out] byte[] report, int length, out int read, IntPtr overlapped);
    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetOutputReport(SafeFileHandle handle, byte[] report, int length);
    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetInputReport(SafeFileHandle handle, [In, Out] byte[] report, int length);
}
