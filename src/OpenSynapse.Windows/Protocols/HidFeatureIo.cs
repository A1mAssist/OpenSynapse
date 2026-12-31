using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum HidPollWait { BeforeRead, AfterMiss, BetweenReads }

// Embedded profiles only. A status poll must never turn into an additional write.
internal readonly record struct HidFeaturePolling(int Sends, int Reads, TimeSpan Delay, TimeSpan Timeout,
    HidPollWait Wait = HidPollWait.BeforeRead, bool RetryReadErrors = false)
{
    private static readonly PackJson Profiles = TrustedHidData.Load("feature-polling");

    internal ValueTask<byte[]?> PollAsync(Func<ValueTask<bool>>? send, Func<Task<byte[]>> read,
        Func<byte[], byte[]?> extract, CancellationToken token)
    {
        var delay = Delay;
        var wait = Wait;
        var retryReadErrors = RetryReadErrors;
        var engine = new HidReportEngine(send is null ? 1 : Sends, Reads);
        return engine.ExchangeAsync(send, async () =>
        {
            if (wait == HidPollWait.BeforeRead) await Task.Delay(delay, token).ConfigureAwait(false);
            byte[]? reply;
            try { reply = await read().ConfigureAwait(false); }
            catch (Win32Exception) when (retryReadErrors) { reply = null; }
            token.ThrowIfCancellationRequested();
            var result = reply is null ? null : extract(reply);
            if (result is null && (wait == HidPollWait.AfterMiss || wait == HidPollWait.BetweenReads && engine.Read < engine.ReadLimit))
                await Task.Delay(delay, token).ConfigureAwait(false);
            return new(result);
        }, token);
    }

    internal static HidFeaturePolling Load(string name, bool allowResend = false)
    {
        var data = Profiles[name].Object("sends", "reads", "delayMs", "timeoutMs", "wait", "retryReadErrors");
        var wait = !data.Has("wait") ? HidPollWait.BeforeRead : data["wait"].Text() switch
        {
            "after-miss" => HidPollWait.AfterMiss, "between-reads" => HidPollWait.BetweenReads,
            _ => throw data["wait"].Error("unsupported-value"),
        };
        return new(data["sends"].Integer(1, allowResend ? 20 : 1), data["reads"].Integer(1, 20),
            TimeSpan.FromMilliseconds(data["delayMs"].Integer(1, 100)), TimeSpan.FromMilliseconds(data["timeoutMs"].Integer(1, 5000)),
            wait, data.Has("retryReadErrors") && data["retryReadErrors"].Boolean());
    }
}

internal interface IHidFeatureChannel : IDisposable
{
    void Send(byte[] report);
    void WriteOutput(byte[] report) => throw new NotSupportedException("No HID output channel.");
    byte[] Read();
    byte[] ReadInput(int length, byte reportId) => throw new NotSupportedException("No HID control input.");
}

internal sealed class HidFeatureChannel(string path, int length, byte reportId,
    string openFailure = "Could not open the HID Feature channel.", string? writeFailure = null, string? readFailure = null)
    : IHidFeatureChannel
{
    private readonly SafeFileHandle _handle = HidFeatureIo.OpenReadWrite(path, openFailure);
    public void Send(byte[] report) => HidFeatureIo.Write(_handle, report, writeFailure);
    public void WriteOutput(byte[] report)
    {
        if (!HidOutputChannel.TryWriteStream(_handle, report, out var written))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "HID output report write failed.");
        if (written != report.Length) throw new IOException($"Short HID output write ({written}/{report.Length}).");
    }
    public byte[] Read() => HidFeatureIo.Read(_handle, length, reportId, readFailure);
    public byte[] ReadInput(int inputLength, byte inputId)
    {
        var report = new byte[inputLength];
        report[0] = inputId;
        if (!HidOutputChannel.TryReadInput(_handle, report))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "HID input report failed.");
        return report;
    }
    public void Dispose() => _handle.Dispose();
}

// The control code and zero-access open are supplied by the host, never by report data.
internal sealed class HidControlWriter(string path, uint controlCode) : IHidOutputChannel
{
    private readonly SafeFileHandle _handle = HidFeatureIo.OpenControl(path);
    public void Write(byte[] report) => HidFeatureIo.Control(_handle, controlCode, report, null);
    public int Read(byte[] buffer) => throw new NotSupportedException("The control writer is send-only.");
    public void Dispose() => _handle.Dispose();
}

// The session owns the handle, endpoint gate and timeout. Capture errors on the calling I/O thread.
internal static class HidFeatureIo
{
    internal static SafeFileHandle OpenReadWrite(string path, string failure) => Open(path, 0xC0000000, failure);
    internal static SafeFileHandle OpenWrite(string path, string failure) => Open(path, 0x40000000, failure);

    internal static SafeFileHandle OpenControl(string path) => Open(path, 0, "Could not open the HID control endpoint.");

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

    internal static byte[] ReadSized(SafeFileHandle handle, int capacity, byte reportId, CancellationToken cancellationToken)
    {
        var response = new byte[capacity];
        response[0] = reportId;
        // hidclass.h: HID_OUT_CTL_CODE(100). Unlike HidD_GetFeature, this reports the actual length.
        const uint ioctlHidGetFeature = 0x000B0192;
        return Control(handle, ioctlHidGetFeature, response, response, cancellationToken, "feature.read");
    }

    // Only the driver owner knows which access the endpoint requires. Do not try a different access on failure.
    internal static byte[] ExchangeControl(string path, uint code, byte[] request, int capacity, bool readWrite,
        CancellationToken token = default)
    {
        var gate = HidEndpointGate.For(path);
        gate.Wait(token);
        try
        {
            HidEndpointGate.ThrowIfNativeCallPending(path);
            using var handle = readWrite ? OpenReadWrite(path, "Could not open the HID control endpoint.") : OpenControl(path);
            token.ThrowIfCancellationRequested();
            return Control(handle, code, request, new byte[capacity], token);
        }
        finally { gate.Release(); }
    }

    internal static byte[] Control(SafeFileHandle handle, uint code, byte[] request, byte[]? response,
        CancellationToken cancellationToken = default, string? failure = null)
    {
        if (!DeviceIoControl(handle, code, request, request.Length, response, response?.Length ?? 0, out var length, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), failure ?? $"HID control 0x{code:X8} failed.");
        if (response is null) return [];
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
        [In, Out] byte[]? output, int outputLength, out int length, IntPtr overlapped);
}
