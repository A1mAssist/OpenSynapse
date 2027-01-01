using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal interface IHidDuplexChannel : IAsyncDisposable
{
    ChannelReader<byte[]> Reports { get; }
    Task WriteCompletion { get; }
    Task StopCompletion => Task.CompletedTask;
    Task WriteAsync(byte[] report, CancellationToken token);
    bool ReadControl(byte[] report, CancellationToken token);
}

internal static class HidDuplexSettings
{
    internal static readonly PackJson Data = TrustedHidData.Load("duplex-channels")
        .Object("writeTimeoutMs", "stopTimeoutMs", "audio", "flash", "control");
    internal static readonly TimeSpan WriteTimeout = TimeSpan.FromMilliseconds(Data["writeTimeoutMs"].Integer(1, 5000));
    internal static readonly TimeSpan StopTimeout = TimeSpan.FromMilliseconds(Data["stopTimeoutMs"].Integer(1, 5000));
}

/// <summary>Owns the duplex HID handle until every overlapped read and write has completed.</summary>
internal sealed class HidDuplexChannel : IHidDuplexChannel
{
    private static readonly Dictionary<string, int> StoppingReaders = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _devicePath;
    private readonly int _reportLength;
    private readonly SafeFileHandle _handle;
    private readonly Channel<byte[]> _reports = Channel.CreateUnbounded<byte[]>();
    private readonly Task _readLoop;
    private readonly object _stopGate = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _writeTask = Task.CompletedTask;
    private volatile bool _stopping;
    private Task? _stopTask;

    internal HidDuplexChannel(string devicePath, int reportLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reportLength);
        lock (StoppingReaders)
        {
            if (StoppingReaders.ContainsKey(devicePath))
                throw new IOException("The previous duplex input reader is still stopping; retry after it closes.");
        }
        _devicePath = devicePath;
        _reportLength = reportLength;
        try
        {
            // A non-seekable collection requires the same FILE_FLAG_OVERLAPPED handle in both directions.
            _handle = CreateFile(devicePath, 0xC0000000, 3, 0, 3, 0x40000000, 0);
            if (_handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the duplex HID control channel.");
            _readLoop = Task.Run(ReadLoopAsync);
        }
        catch
        {
            _handle?.Dispose();
            _stop.Dispose();
            throw;
        }
    }

    public ChannelReader<byte[]> Reports => _reports.Reader;
    public Task WriteCompletion => _writeTask;
    public Task StopCompletion { get { lock (_stopGate) return _stopTask ?? Task.CompletedTask; } }

    // A synchronous control read must not block or share the interrupt handle. No write access or fallback.
    public bool ReadControl(byte[] report, CancellationToken token)
    {
        using var handle = CreateFile(_devicePath, 0x80000000, 3, 0, 3, 0, 0);
        token.ThrowIfCancellationRequested();
        return !handle.IsInvalid && HidOutputChannel.TryReadInput(handle, report);
    }

    public async Task WriteAsync(byte[] report, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        deadline.CancelAfter(HidDuplexSettings.WriteTimeout);
        var token = deadline.Token;
        Task<int> write;
        lock (_stopGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            // Windows cancels pending I/O when its submitting thread exits.
            write = Task.Run(() => TransferAsync(report, write: true, token));
            _writeTask = write;
        }
        try
        {
            if (await write.WaitAsync(token).ConfigureAwait(false) != report.Length)
                throw new IOException("The duplex HID output report was only partially written.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_stopping)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new IOException("The duplex HID output report write timed out.");
        }
        catch
        {
            // An unfinished write must retain its buffer and handle until the driver completes it.
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? failure = null;
        try
        {
            var buffer = new byte[_reportLength];
            while (!_stopping)
            {
                var read = await TransferAsync(buffer, write: false, _stop.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    if (_stopping) break;
                    throw new IOException("The duplex HID input channel closed before a response arrived.");
                }
                _reports.Writer.TryWrite(buffer[..read]);
            }
        }
        catch (Exception) when (_stopping) { }
        catch (Win32Exception exception)
        {
            failure = new IOException(
                $"Duplex HID input failed (Win32 {exception.NativeErrorCode}): {exception.Message}", exception);
        }
        catch (IOException exception) { failure = exception; }
        finally
        {
            _reports.Writer.TryComplete(failure);
        }
    }

    private async Task<int> TransferAsync(byte[] buffer, bool write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var completed = new EventWaitHandle(false, EventResetMode.AutoReset);
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        var overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<OverlappedData>());
        try
        {
            Marshal.StructureToPtr(new OverlappedData
            {
                EventHandle = completed.SafeWaitHandle.DangerousGetHandle(),
            }, overlapped, false);
            uint transferred;
            var success = write
                ? WriteFile(_handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, out transferred, overlapped)
                : ReadFile(_handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, out transferred, overlapped);
            if (success) return checked((int)transferred);
            var error = Marshal.GetLastWin32Error();
            if (error != 997) throw new Win32Exception(error, $"Duplex HID report transfer failed (Win32 {error}).");

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = ThreadPool.RegisterWaitForSingleObject(completed,
                static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
                completion, Timeout.Infinite, executeOnlyOnce: true);
            try
            {
                // Register after submission so cancellation cannot miss an operation about to start.
                using var cancellation = cancellationToken.Register(() => CancelIoEx(_handle, overlapped));
                await completion.Task.ConfigureAwait(false);
                if (!GetOverlappedResult(_handle, overlapped, out transferred, false))
                {
                    error = Marshal.GetLastWin32Error();
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new Win32Exception(error, $"Duplex HID report transfer failed (Win32 {error}).");
                }
                return checked((int)transferred);
            }
            finally { wait.Unregister(null); }
        }
        finally
        {
            Marshal.FreeHGlobal(overlapped);
            pin.Free();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task stop;
        lock (_stopGate)
        {
            if (_stopTask is null)
            {
                _stopping = true;
                _reports.Writer.TryComplete();
                lock (StoppingReaders)
                {
                    StoppingReaders.TryGetValue(_devicePath, out var count);
                    StoppingReaders[_devicePath] = count + 1;
                }
                _stop.Cancel();
                _stopTask = StopAsync();
            }
            stop = _stopTask;
        }
        try { await stop.WaitAsync(HidDuplexSettings.StopTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    private async Task StopAsync()
    {
        try { await Task.WhenAll(_readLoop, _writeTask).ConfigureAwait(false); }
        catch (Exception) { /* The query or input channel already reports the I/O failure. */ }
        finally
        {
            _handle.Dispose();
            _stop.Dispose();
            lock (StoppingReaders)
            {
                var remaining = StoppingReaders[_devicePath] - 1;
                if (remaining == 0) StoppingReaders.Remove(_devicePath);
                else StoppingReaders[_devicePath] = remaining;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OverlappedData
    {
        internal nint Internal;
        internal nint InternalHigh;
        internal uint Offset;
        internal uint OffsetHigh;
        internal nint EventHandle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle handle, nint buffer, uint bytesToRead,
        out uint bytesRead, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle handle, nint buffer, uint bytesToWrite,
        out uint bytesWritten, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(SafeFileHandle handle, nint overlapped,
        out uint bytesTransferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle handle, nint overlapped);
}
