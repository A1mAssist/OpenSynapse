using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// Embedded profiles only. A status poll must never turn into an additional write.
internal readonly record struct HidFeaturePolling(int Sends, int Reads, TimeSpan Delay, TimeSpan Timeout)
{
    private static readonly PackJson Profiles = TrustedHidData.Load("feature-polling");

    internal ValueTask<byte[]?> PollAsync(Func<Task<byte[]>> read, Func<byte[], byte[]?> extract, CancellationToken token)
    {
        var delay = Delay;
        return new HidReportEngine(1, Reads).ExchangeAsync(null, async () =>
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
            var reply = await read().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new(extract(reply));
        }, token);
    }

    internal static HidFeaturePolling Load(string name, bool allowResend = false)
    {
        var data = Profiles[name].Object("sends", "reads", "delayMs", "timeoutMs");
        return new(data["sends"].Integer(1, allowResend ? 20 : 1), data["reads"].Integer(1, 20),
            TimeSpan.FromMilliseconds(data["delayMs"].Integer(1, 100)), TimeSpan.FromMilliseconds(data["timeoutMs"].Integer(1, 5000)));
    }
}

// The session owns the handle, endpoint gate and timeout. Capture errors on the calling I/O thread.
internal static class HidFeatureIo
{
    internal static SafeFileHandle OpenReadWrite(string path, string failure) => Open(path, 0xC0000000, failure);
    internal static SafeFileHandle OpenWrite(string path, string failure) => Open(path, 0x40000000, failure);

    private static SafeFileHandle Open(string path, uint access, string failure)
    {
        var handle = CreateFile(path, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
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

    internal static readonly HidFeaturePolling ShortFeature = HidFeaturePolling.Load("shortFeature", allowResend: true);

    // Reopen on a resend, not on each poll. Cancelling the native worker must dispose the last handle too.
    internal static byte[] Query(string path, byte[] request, Func<byte[], HidReply> evaluate,
        string openFailure, string writeFailure, string readFailure, Func<string?, byte[]?, string> timeout,
        CancellationToken token)
    {
        SafeFileHandle? handle = null;
        string? lastReadError = null;
        byte[]? lastResponse = null;
        void Send()
        {
            handle?.Dispose();
            handle = OpenReadWrite(path, openFailure);
            token.ThrowIfCancellationRequested();
            Write(handle, request, writeFailure);
        }
        HidReply Receive()
        {
            Thread.Sleep(ShortFeature.Delay);
            token.ThrowIfCancellationRequested();
            var response = new byte[request.Length];
            response[0] = request[0];
            if (Transfer(handle!, response, write: false) is (false, var error))
            {
                lastReadError = new Win32Exception(error, readFailure).Message;
                return HidReply.ReadAgain;
            }
            lastResponse = response;
            return evaluate(response);
        }
        try
        {
            return new HidReportEngine(ShortFeature.Sends, ShortFeature.Reads).Exchange(Send, Receive, token)
                ?? throw new TimeoutException(timeout(lastReadError, lastResponse));
        }
        finally { handle?.Dispose(); }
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
