using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Reads Razer report 4 (or the wireless slave report 8) from the private HID
/// collections. A failed read is non-fatal; normal keyboard and mouse triggers
/// keep working.
/// </summary>
internal sealed class RazerPrivateKeyInput : IDisposable
{
    /// <summary>
    /// Allows a host runtime to observe decoded private keys without taking ownership
    /// of the reader. Subscribers must catch their own failures; a broken observer
    /// must not stop macro or profile-key handling.
    /// </summary>
    internal static event Action<MacroInput, bool>? Observed;

    private const ushort RazerVendorId = 0x1532;
    // Product 710 (0x02C6) is the only Blade whose private keys are owned by the
    // filter-driven runtime. Mice use the same MI_01 Col04/05 collections for
    // their DPI and profile keys, so the path filter must not be product-blind.
    private const ushort BladeKeyboardProductId = 0x02C6;
    private const byte RazerKeyReportId = 4;
    private const byte SlaveKeyReportId = 8;
    private const byte DevicePickUpKey = 93;
    private const byte DevicePutDownKey = 94;
    private const ushort MonitorStandProductId = 0x0F59;
    private const ushort LaptopMonitorStandProductId = 0x0F5A;
    // A collection that stays unreadable is the difference between "the mouse
    // never sent the key" and "we stopped listening", and it used to be logged
    // once for the whole session.
    private const long FailureLogIntervalMilliseconds = 5 * 60 * 1000;

    private readonly Action<MacroInput, bool> _handler;
    private readonly Action<MacroInput>? _cancelled;
    private readonly Action? _wirelessConnectionChanged;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Func<CancellationToken, Task<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>> _findInterfaces;
    private readonly Func<WindowsHidDiscovery.HidInterfaceDescriptor, Stream> _openStream;
    private readonly Func<bool>? _suspended;
    private readonly Dictionary<string, HashSet<int>> _pressed =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (WindowsHidDiscovery.HidInterfaceDescriptor Device, Stream Stream, Task Completion)> _readers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _openFailureLoggedAt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loggedReaders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string DevicePath, byte ReportId)> _loggedReports = [];
    private readonly object _gate = new();
    private long _noCollectionsLoggedAt;
    private CancellationTokenSource _readerSuspension = new();
    private int _readersSuspended;
    private Task? _completion;
    private bool _started;
    private bool _disposed;
    internal TimeSpan ReaderReadTimeout { get; set; } = TimeSpan.FromMinutes(5);
    internal TimeSpan ScanInterval { get; set; } = TimeSpan.FromSeconds(5);
    internal TimeSpan SuspendPollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
    internal int ActiveReaderCount
    {
        get
        {
            lock (_gate)
                return _readers.Values.Count(reader => !reader.Completion.IsCompleted);
        }
    }

    internal RazerPrivateKeyInput(Action<MacroInput, bool> handler, Action<string>? log = null,
        Action<MacroInput>? cancelled = null,
        Func<CancellationToken, Task<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>>? findInterfaces = null,
        Func<WindowsHidDiscovery.HidInterfaceDescriptor, Stream>? openStream = null,
        Action? wirelessConnectionChanged = null,
        Func<bool>? suspended = null)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _log = log;
        _cancelled = cancelled;
        _wirelessConnectionChanged = wirelessConnectionChanged;
        _lifetimeToken = _stop.Token;
        _findInterfaces = findInterfaces ?? (token => WindowsHidDiscovery.FindVendorInterfacesAsync(RazerVendorId, token));
        _openStream = openStream ?? OpenReadStream;
        _suspended = suspended;
    }

    // The returned task is the selected reader's lifetime, not just the discovery attempt.
    internal async Task<Task?> GetReaderCompletionAsync(
        ushort productId, string instanceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_suspended?.Invoke() == true || Volatile.Read(ref _readersSuspended) != 0)
        {
            return null;
        }

        Task? FindReader()
        {
            lock (_gate)
                return _disposed ? null : _readers.Values.FirstOrDefault(reader =>
                    reader.Device.ProductId == productId &&
                    StringComparer.OrdinalIgnoreCase.Equals(reader.Device.PhysicalDeviceKey, instanceId) &&
                    !reader.Completion.IsCompleted).Completion;
        }

        if (FindReader() is { } running) return running;
        await ReadAvailableAsync(cancellationToken).ConfigureAwait(false);
        return FindReader();
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("Razer private key input is already running.");
        }

        _started = true;
        _completion = Task.Run(() => RunAsync(_lifetimeToken));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        var closed = DisposeStreams();
        if (closed > 0)
            _log?.Invoke($"Razer private key input: closed {closed} reader(s)");

        try
        {
            _completion?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
        }
        _stop.Dispose();
    }

    /// <summary>
    /// Closes active read streams immediately. Pending overlapped reads on the
    /// receiver keep the HID collection open past the display idle timeout, so
    /// skipping new scans alone is not enough to let Windows power down the link.
    /// </summary>
    internal int Suspend()
    {
        if (_disposed) return 0;
        CancellationTokenSource suspension;
        List<Stream> streams;
        lock (_gate)
        {
            if (_readersSuspended != 0) return 0;
            _readersSuspended = 1;
            suspension = _readerSuspension;
            _readerSuspension = new CancellationTokenSource();
            streams = _readers.Values.Select(reader => reader.Stream).ToList();
            _readers.Clear();
            _pressed.Clear();
        }

        suspension.Cancel();
        foreach (var stream in streams)
        {
            try { stream.Dispose(); }
            catch { /* The reader may already have torn down the handle. */ }
        }
        _log?.Invoke($"Razer private key input: suspended {streams.Count} reader(s)");
        return streams.Count;
    }

    internal void Resume()
    {
        if (_disposed) return;
        Volatile.Write(ref _readersSuspended, 0);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (_suspended?.Invoke() == true)
            {
                Suspend();
                try
                {
                    await Task.Delay(SuspendPollInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                continue;
            }
            Resume();
            try
            {
                // Readers now live across scans, so clearing held keys here
                // would drop the release report of a key the user is holding.
                await ReadAvailableAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Private key reports are an optional extension to Raw Input.
            }

            try
            {
                await Task.Delay(ScanInterval, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ReadAvailableAsync(CancellationToken cancellationToken)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await ReadAvailableCoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { _scanGate.Release(); }
    }

    private async Task ReadAvailableCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed || Volatile.Read(ref _readersSuspended) != 0) return;
        var interfaces = await _findInterfaces(cancellationToken).ConfigureAwait(false);
        if (_disposed || Volatile.Read(ref _readersSuspended) != 0) return;
        var candidates = interfaces
            .Where(IsPrivateCollection)
            .GroupBy(device => device.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        if (candidates.Length == 0)
        {
            var now = Environment.TickCount64;
            if (now - _noCollectionsLoggedAt >= FailureLogIntervalMilliseconds)
            {
                _noCollectionsLoggedAt = now;
                _log?.Invoke("Razer private key input: no readable VID_1532 collections");
            }
            return;
        }
        foreach (var device in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed)
            {
                break;
            }
            if (Volatile.Read(ref _readersSuspended) != 0)
            {
                break;
            }

            lock (_gate)
            {
                // A live reader already owns this collection. Reopening it on
                // every scan would steal reports from the running reader.
                if (_readers.TryGetValue(device.DevicePath, out var reader) && !reader.Completion.IsCompleted)
                {
                    continue;
                }
            }

            try
            {
                var stream = _openStream(device);
                CancellationToken suspensionToken;
                lock (_gate)
                {
                    if (_disposed || Volatile.Read(ref _readersSuspended) != 0)
                    {
                        stream.Dispose();
                        break;
                    }

                    suspensionToken = _readerSuspension.Token;
                }

                // Both process shutdown and a display/lock suspend release the
                // pending overlapped read instead of waiting for a 5-minute timeout.
                var completion = ReadLoopWithSuspensionAsync(device, stream, suspensionToken);
                lock (_gate)
                {
                    if (_disposed || Volatile.Read(ref _readersSuspended) != 0)
                    {
                        stream.Dispose();
                        break;
                    }
                    _readers[device.DevicePath] = (device, stream, completion);
                }

                if (_loggedReaders.Add(device.DevicePath))
                {
                    _log?.Invoke(
                        $"Razer private key input: listening {device.DevicePath} usage=0x{device.UsagePage:X4}:0x{device.Usage:X4} input={device.InputReportByteLength}");
                }

                // Do not await: one long-lived device must not stop a device
                // plugged in later from getting its own reader.
                _ = completion.ContinueWith(
                        _ => RemoveReader(device.DevicePath, stream),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
            }
            catch (Exception exception) when (
                exception is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A collection may be present but not readable. Skip it and
                // keep the other collections on the same device available.
                if (ShouldLogFailure(device.DevicePath))
                {
                    _log?.Invoke(
                        $"Razer private key input: {device.DevicePath} open failed: {exception.Message}");
                }
            }
        }
    }

    private async Task ReadLoopWithSuspensionAsync(
        WindowsHidDiscovery.HidInterfaceDescriptor device,
        Stream stream,
        CancellationToken suspensionToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken, suspensionToken);
        await ReadLoopAsync(device, stream, linked.Token).ConfigureAwait(false);
    }

    private void RemoveReader(string devicePath, Stream stream)
    {
        lock (_gate)
        {
            if (_readers.TryGetValue(devicePath, out var tracked) && !ReferenceEquals(tracked.Stream, stream))
            {
                // A newer reader replaced this one; leave it alone.
                stream.Dispose();
                return;
            }

            _readers.Remove(devicePath);
        }

        stream.Dispose();
    }

    internal async Task ReadLoopAsync(
        WindowsHidDiscovery.HidInterfaceDescriptor device,
        Stream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Max(16, (int)device.InputReportByteLength)];
        var keys = new HashSet<byte>();
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readTimeout.CancelAfter(ReaderReadTimeout);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int length;
                try
                {
                    length = await stream.ReadAsync(buffer, readTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (
                    !cancellationToken.IsCancellationRequested && readTimeout.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"No private HID report arrived within {ReaderReadTimeout}.");
                }
                readTimeout.CancelAfter(ReaderReadTimeout);
                if (Volatile.Read(ref _readersSuspended) != 0 ||
                    _suspended?.Invoke() == true)
                {
                    break;
                }

                if (length == 0)
                {
                    throw new EndOfStreamException("The private HID collection was disconnected.");
                }

                if (length < 2)
                {
                    continue;
                }

                var reportKey = (device.DevicePath, buffer[0]);
                bool firstReport;
                lock (_gate)
                {
                    firstReport = _loggedReports.Add(reportKey);
                }
                if (firstReport)
                {
                    _log?.Invoke(
                        $"Razer private key input: {device.DevicePath} report id=0x{buffer[0]:X2} len={length} data={Convert.ToHexString(buffer.AsSpan(0, Math.Min(length, 16)))}");
                }

                if (IsWirelessConnectionNotification(buffer.AsSpan(0, length)))
                {
                    _wirelessConnectionChanged?.Invoke();
                    continue;
                }

                if (buffer[0] is not (RazerKeyReportId or SlaveKeyReportId))
                {
                    continue;
                }

                var current = new HashSet<byte>();
                for (var index = 1; index < length; index++)
                {
                    if (buffer[index] != 0)
                    {
                        current.Add(buffer[index]);
                    }
                }

                foreach (var key in keys.Except(current).Order())
                {
                    Publish(device, key, isDown: false);
                }
                foreach (var key in current.Except(keys).Order())
                {
                    Publish(device, key, isDown: true);
                }
                keys = current;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // HID collections can disappear on wireless reconnects. Keep the
            // other readers alive; the hook is detached and reattached later.
            if (!cancellationToken.IsCancellationRequested && ShouldLogFailure(device.DevicePath))
            {
                _log?.Invoke($"Razer private key input: {device.DevicePath} read failed: {exception.Message}; will reopen");
            }
        }
        finally
        {
            // A vanished stream never sends the release report.
            foreach (var key in keys.Order())
            {
                Publish(device, key, isDown: false, cancelled: true);
            }
        }
    }

    private void Publish(
        WindowsHidDiscovery.HidInterfaceDescriptor device,
        byte key,
        bool isDown,
        bool cancelled = false)
    {
        // These are dock/undock notifications, not physical buttons.
        if (key is DevicePickUpKey or DevicePutDownKey)
        {
            return;
        }
        if (_disposed)
        {
            return;
        }

        var input = new MacroInput
        {
            Kind = MacroInputKind.RazerKey,
            DeviceId = device.ProductId,
            InstanceId = device.PhysicalDeviceKey,
            DeviceName = string.IsNullOrWhiteSpace(device.ProductName)
                ? $"Razer {device.ProductId:X4}"
                : device.ProductName,
            RazerKeyCode = key,
        };
        // Suspension clears the live pressed sets, but a reader that was torn
        // down still owns the keys it saw go down. Deliver those cancellations
        // so macro state releases without injecting anything into Windows.
        if (cancelled)
        {
            lock (_gate)
            {
                if (_pressed.TryGetValue(device.PhysicalDeviceKey, out var keys))
                    keys.Remove(key);
            }
            if (_cancelled is not null) _cancelled(input);
            else if (Volatile.Read(ref _readersSuspended) == 0) _handler(input, false);
            return;
        }
        if (Volatile.Read(ref _readersSuspended) != 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_pressed.TryGetValue(device.PhysicalDeviceKey, out var keys))
            {
                keys = [];
                _pressed[device.PhysicalDeviceKey] = keys;
            }

            if (isDown ? !keys.Add(key) : !keys.Remove(key))
            {
                return;
            }
        }

        _handler(input, isDown);
        if (Observed is { } observed)
        {
            try { observed(input, isDown); }
            catch { /* Observation is best effort and must not take down the reader. */ }
        }
    }

    internal static bool IsWirelessConnectionNotification(ReadOnlySpan<byte> report) =>
        report.Length >= 4 && report[2] is 2 or 3 &&
        ((report[0] == 5 && report[1] == 9) ||
         (report[0] == 9 && report[1] == 0x35 && report.Length >= 6));

    internal static bool IsPrivateCollection(WindowsHidDiscovery.HidInterfaceDescriptor device) =>
        device.VendorId == RazerVendorId &&
        device.ProductId != 0 &&
        !RazerHeadsetChannelCatalog.IsKnown(device.ProductId) &&
        // Tartarus Pro's report 6 is owned by its mapping session, including recovery.
        device.ProductId != RazerKeypadInputCatalog.ProductId &&
        device.InputReportByteLength > 0 &&
        // Windows owns the keyboard alias; its input stays on Raw Input.
        // Opening it for GenericRead fails on every scan even for a mouse PID.
        !device.DevicePath.EndsWith(@"\kbd", StringComparison.OrdinalIgnoreCase) &&
        // The vendor key collection is Usage 0x0000/0x0080 under the
        // generic-desktop page (0x0001). Checking UsagePage skipped every
        // Razer mouse whose private keys live there. Mice also send the
        // 16-byte report 4 through their keyboard-protocol collection
        // (Usage 0x0006); do not open that stream for real keyboards.
        (device.Usage is 0x0000 or 0x0080 ||
         device.UsagePage == 0x0001 &&
         device.Usage == 0x0006 &&
         device.InputReportByteLength == 16 &&
         IsMouseProduct(device.ProductId) ||
         IsMonitorStandProduct(device.ProductId) &&
         device.InputReportByteLength >= 5) &&
        // Blade keyboards publish every M-key, Fn shortcut and the microphone indicator
        // as report 4 on MI_01 Col04/Col05. The Product 710 filter runtime owns that
        // stream, and a second reader takes the reports away from it. Mice put their
        // DPI/profile keys on those same collections, so scope this to the Blade.
        !(device.ProductId == BladeKeyboardProductId &&
          IsBladeVendorEventCollection(device.DevicePath));

    private static bool IsMouseProduct(ushort productId)
    {
        var hid = RazerHidDeviceCatalog.BuiltIn.Find(RazerVendorId, productId);
        if (hid is not null)
        {
            return hid.Category == DeviceCategory.Mouse;
        }

        return RazerDeviceRegistry.BuiltIn.Find(RazerVendorId, productId)?.Category ==
            DeviceCategory.Mouse;
    }

    internal static bool IsMonitorStandProduct(ushort productId) =>
        productId is MonitorStandProductId or LaptopMonitorStandProductId;

    private static bool IsBladeVendorEventCollection(string path) =>
        path.Contains("&MI_01&COL04#", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("&MI_01&COL05#", StringComparison.OrdinalIgnoreCase);

    private bool ShouldLogFailure(string devicePath)
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;
            if (_openFailureLoggedAt.TryGetValue(devicePath, out var last) &&
                now - last < FailureLogIntervalMilliseconds)
            {
                return false;
            }

            _openFailureLoggedAt[devicePath] = now;
            return true;
        }
    }

    private int DisposeStreams()
    {
        List<Stream> streams;
        lock (_gate)
        {
            streams = _readers.Values.Select(reader => reader.Stream).ToList();
            _readers.Clear();
        }

        // Dispose outside the lock: a completing read publishes its release and
        // would otherwise wait on the same lock from the continuation.
        foreach (var stream in streams)
        {
            try { stream.Dispose(); }
            catch { /* Keep releasing the remaining collections. */ }
        }
        return streams.Count;
    }

    private static Stream OpenReadStream(WindowsHidDiscovery.HidInterfaceDescriptor device)
    {
        var handle = NativeMethods.CreateFile(
            device.DevicePath,
            NativeMethods.GenericRead,
            NativeMethods.FileShareRead | NativeMethods.FileShareWrite,
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            NativeMethods.FileFlagOverlapped,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error,
                $"Could not open a Razer private HID collection: win32={error} ({new Win32Exception(error).Message}).");
        }

        var inner = new FileStream(
            handle,
            FileAccess.Read,
            Math.Max(16, (int)device.InputReportByteLength),
            isAsync: true);
        return new CancellableHidReadStream(inner);
    }

    /// <summary>
    /// FileStream cancellation is cooperative. Closing a HID collection while an
    /// overlapped read is still pending can leave the receiver handle open until
    /// its read timeout fires. CancelIoEx completes that pending IRP first so
    /// suspend/dispose actually release the collection.
    /// </summary>
    private sealed class CancellableHidReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly SafeFileHandle _handle;
        private int _disposed;

        internal CancellableHidReadStream(FileStream inner)
        {
            _inner = inner;
            _handle = inner.SafeFileHandle;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { NativeMethods.CancelIoEx(_handle, IntPtr.Zero); }
                catch { /* The read may already have completed. */ }
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private static class NativeMethods
    {
        internal const uint GenericRead = 0x80000000;
        internal const uint FileShareRead = 0x00000001;
        internal const uint FileShareWrite = 0x00000002;
        internal const uint OpenExisting = 3;
        internal const uint FileFlagOverlapped = 0x40000000;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFile(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);
    }
}
