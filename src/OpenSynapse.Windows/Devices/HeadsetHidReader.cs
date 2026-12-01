using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>Owns one synchronous input reader until its native call and handle have closed.</summary>
internal sealed class HeadsetHidReader : IAsyncDisposable
{
    private static readonly Dictionary<string, int> StoppingReaders = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _devicePath;
    private readonly int _reportLength;
    private readonly SafeFileHandle _handle;
    private readonly Channel<byte[]> _reports = Channel.CreateUnbounded<byte[]>();
    private readonly Task _readLoop;
    private readonly object _stopGate = new();
    private uint _threadId;
    private volatile bool _stopping;
    private Task? _stopTask;
    private bool _registeredStopping;
    private bool _closed;

    internal HeadsetHidReader(string devicePath, int reportLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reportLength);
        RazerFeatureTransport.ThrowIfNativeCallPending(devicePath);
        lock (StoppingReaders)
        {
            if (StoppingReaders.ContainsKey(devicePath))
                throw new IOException("The previous headset input reader is still stopping; retry after it closes.");
        }
        _devicePath = devicePath;
        _reportLength = reportLength;
        try
        {
            _handle = CreateFile(devicePath, 0xC0000000, 3, 0, 3, 0, 0);
            if (_handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the headset HID control channel.");
            _readLoop = Task.Factory.StartNew(ReadLoop, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            _handle?.Dispose();
            throw;
        }
    }

    internal ChannelReader<byte[]> Reports => _reports.Reader;
    internal Task Completion => _readLoop;

    private void ReadLoop()
    {
        lock (_stopGate) _threadId = CancellableNativeCall.CurrentThreadId;
        Exception? failure = null;
        try
        {
            var buffer = new byte[_reportLength];
            while (!_stopping)
            {
                if (!ReadFile(_handle, buffer, (uint)buffer.Length, out var read, 0))
                {
                    if (_stopping) break;
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Headset HID input report read failed.");
                }
                if (read == 0)
                {
                    if (_stopping) break;
                    throw new IOException("The headset HID input channel closed before a response arrived.");
                }
                _reports.Writer.TryWrite(buffer[..(int)read]);
            }
        }
        catch (Exception) when (_stopping) { }
        catch (Win32Exception exception)
        {
            failure = new IOException(
                $"Headset HID input failed (Win32 {exception.NativeErrorCode}): {exception.Message}", exception);
        }
        catch (IOException exception) { failure = exception; }
        finally
        {
            // The cancelling task must never target this thread after it exits.
            lock (_stopGate) _threadId = 0;
            try { _handle.Dispose(); }
            finally
            {
                _reports.Writer.TryComplete(failure);
                lock (StoppingReaders)
                {
                    _closed = true;
                    if (_registeredStopping)
                    {
                        var remaining = StoppingReaders[_devicePath] - 1;
                        if (remaining == 0) StoppingReaders.Remove(_devicePath);
                        else StoppingReaders[_devicePath] = remaining;
                    }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task stop;
        lock (_stopGate)
        {
            _stopping = true;
            _reports.Writer.TryComplete();
            lock (StoppingReaders)
            {
                if (!_closed && !_registeredStopping)
                {
                    StoppingReaders.TryGetValue(_devicePath, out var count);
                    StoppingReaders[_devicePath] = count + 1;
                    _registeredStopping = true;
                }
            }
            stop = _stopTask ??= CancelUntilStoppedAsync();
        }
        try { await stop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    private async Task CancelUntilStoppedAsync()
    {
        while (!_readLoop.IsCompleted)
        {
            lock (_stopGate) CancellableNativeCall.CancelSynchronousIo(_threadId);
            // A cancellation can precede ReadFile entering the driver. Retry until it exits;
            // An uncooperative driver blocks new opens until its handle actually closes.
            await Task.WhenAny(_readLoop, Task.Delay(50)).ConfigureAwait(false);
        }
        await _readLoop.ConfigureAwait(false);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, uint bytesToRead,
        out uint bytesRead, nint overlapped);
}
