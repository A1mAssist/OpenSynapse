using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Displays;
using OpenSynapse.Windows.Protocols;
using global::Windows.Foundation.Metadata;
using global::Windows.Graphics.Capture;
using global::Windows.Graphics.DirectX;
using global::Windows.Graphics.DirectX.Direct3D11;
using global::Windows.Graphics.Imaging;
using global::Windows.Security.Authorization.AppCapabilityAccess;

namespace OpenSynapse.Windows.Lighting;

internal enum AmbientCaptureFailure
{
    Unsupported,
    PermissionDenied,
    TopologyUnavailable,
    CaptureFailed,
}

internal sealed class AmbientCaptureException(
    AmbientCaptureFailure failure,
    string message,
    Exception? innerException = null) : InvalidOperationException(message, innerException)
{
    public AmbientCaptureFailure Failure { get; } = failure;
}

internal sealed record AmbientCaptureFrame(
    IReadOnlyList<RazerRgb> Pixels,
    int Width,
    int Height)
{
    /// <summary>
    /// Downscaled copy of the whole captured crop. <see cref="Pixels"/> samples only
    /// the screen edge band for the Blade matrix; screen-sampling effects need the
    /// full picture to read an arbitrary region.
    /// </summary>
    public IReadOnlyList<RazerRgb> ScreenPixels { get; init; } = Pixels;

    public int ScreenWidth { get; init; } = Width;

    public int ScreenHeight { get; init; } = Height;
}

internal sealed record RawDisplayFrame(
    byte[] Bgra,
    int Width,
    int Height,
    int Stride)
{
    public TimeSpan ReadbackDuration { get; init; }

    public TimeSpan FrameWaitDuration { get; init; }

    public string? CapturePath { get; init; }
}

internal interface IDisplayCaptureSession : IAsyncDisposable
{
    ValueTask<RawDisplayFrame> ReadFrameAsync(CancellationToken cancellationToken);

    void SetCaptureInterval(TimeSpan interval) { }
}

internal sealed partial class WindowsDisplayCaptureAdapter : ILightingInputAdapter
{
    private const double DefaultEdgeBandFraction = 0.08;
    internal static readonly TimeSpan CaptureInterval = TimeSpan.FromMilliseconds(40);

    internal static TimeSpan IntervalForReadback(TimeSpan readbackDuration)
    {
        // Keep readback near 20% of a cycle; waiting for a new desktop frame is not GPU work.
        var milliseconds = Math.Ceiling(readbackDuration.TotalMilliseconds * 5 / 10) * 10;
        return TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, CaptureInterval.TotalMilliseconds, 250));
    }

    internal static TimeSpan NextCaptureInterval(TimeSpan current, TimeSpan readbackDuration)
    {
        var target = IntervalForReadback(readbackDuration);
        // Back off at once, but do not return to 25 fps on the first fast frame after a stall.
        return TimeSpan.FromMilliseconds(Math.Max(target.TotalMilliseconds, current.TotalMilliseconds - 40));
    }

    /// <summary>Coarse full-screen grid; screen effects average within this image.</summary>
    internal const int ScreenSampleColumns = 32;
    internal const int ScreenSampleRows = 18;
    private readonly Func<CancellationToken, ValueTask<IDisplayCaptureSession>> _openSession;
    private readonly double _edgeBandFraction;
    private readonly LocalDiagnosticLog? _log;
    private Channel<AmbientCaptureFrame> _frames = CreateFrameChannel();
    private readonly object _lifecycleGate = new();
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private AmbientCaptureFrame? _latest;
    private int _disposed;

    internal WindowsDisplayCaptureAdapter(LocalDiagnosticLog? log = null)
        : this(WindowsGraphicsCaptureSession.OpenInternalDisplayAsync, DefaultEdgeBandFraction, log ?? LocalDiagnosticLog.Default)
    {
    }

    internal WindowsDisplayCaptureAdapter(
        Func<IDisplayCaptureSession> openSession,
        double edgeBandFraction = DefaultEdgeBandFraction,
        TimeSpan? frameWaitTimeout = null,
        Func<(nint Window, uint InputTime)>? readCaptureActivity = null,
        LocalDiagnosticLog? log = null)
        : this(_ => ValueTask.FromResult(openSession()), edgeBandFraction, log)
    {
        if (frameWaitTimeout is { } timeout)
        {
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(frameWaitTimeout));
            _frameWaitTimeout = timeout;
        }
        _readCaptureActivity = readCaptureActivity ?? (() => default);
    }

    private WindowsDisplayCaptureAdapter(
        Func<CancellationToken, ValueTask<IDisplayCaptureSession>> openSession,
        double edgeBandFraction,
        LocalDiagnosticLog? log = null)
    {
        _openSession = openSession ?? throw new ArgumentNullException(nameof(openSession));
        if (double.IsNaN(edgeBandFraction) || edgeBandFraction is <= 0 or > 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(edgeBandFraction));
        }
        _edgeBandFraction = edgeBandFraction;
        _log = log;
    }

    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        IDisplayCaptureSession? session = null;
        try
        {
            session = await _openSession(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested && IsTransientCaptureFailure(exception))
        {
            _log?.TryWrite("ambient-capture", $"Start interrupted; retrying: {exception}");
        }
        var sessionOwnedByWorker = false;
        try
        {
            lock (_lifecycleGate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_worker is not null)
                {
                    throw new InvalidOperationException("Ambient Awareness is already running.");
                }

                _frames = CreateFrameChannel();
                _latest = null;
                _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _worker = Task.Run(
                    () => CaptureAsync(session, _frames.Writer, _stop.Token),
                    CancellationToken.None);
                sessionOwnedByWorker = true;
            }
        }
        finally
        {
            if (!sessionOwnedByWorker && session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public ValueTask StopAsync() => new(StopCoreAsync());

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
    }

    internal async ValueTask<AmbientCaptureFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Task worker;
        lock (_lifecycleGate)
        {
            worker = _worker ?? throw new InvalidOperationException("Ambient Awareness is not running.");
        }
        if (worker.IsFaulted)
        {
            return await FaultedFrameAsync(worker).ConfigureAwait(false);
        }

        if (_frames.Reader.TryRead(out var frame))
        {
            while (_frames.Reader.TryRead(out var newer))
            {
                frame = newer;
            }
            return _latest = frame;
        }
        if (_latest is not null)
        {
            return _latest;
        }

        try
        {
            frame = await _frames.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(
                exception.InnerException).Throw();
            throw;
        }
        while (_frames.Reader.TryRead(out var newer))
        {
            frame = newer;
        }
        return _latest = frame;
    }

    internal static RawDisplayFrame CopyPixels(SoftwareBitmap bitmap, int width, int height,
        byte[]? reusable = null)
    {
        if (width <= 0 || height <= 0 || width > bitmap.PixelWidth || height > bitmap.PixelHeight)
        {
            throw new AmbientCaptureException(
                AmbientCaptureFailure.TopologyUnavailable,
                "Windows returned invalid display capture dimensions.");
        }
        if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
        {
            throw new AmbientCaptureException(
                AmbientCaptureFailure.CaptureFailed,
                "Windows returned a display capture frame that is not BGRA8.");
        }

        var stride = checked(width * 4);
        var length = checked(stride * height);
        var bytes = reusable?.Length == length ? reusable : new byte[length];
        using var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        var access = WinRT.CastExtensions.As<IMemoryBufferByteAccess>(reference);
        access.GetBuffer(out var address, out var capacity);
        var plane = buffer.GetPlaneDescription(0);
        if (plane.Stride < stride || plane.StartIndex < 0 ||
            (long)plane.StartIndex + (long)(height - 1) * plane.Stride + stride > capacity)
            throw new InvalidDataException("The capture bitmap buffer is shorter than its declared dimensions.");
        if (plane.Stride == stride)
            Marshal.Copy(address + plane.StartIndex, bytes, 0, length);
        else
        {
            for (var row = 0; row < height; row++)
                Marshal.Copy(address + plane.StartIndex + row * plane.Stride, bytes, row * stride, stride);
        }
        return new RawDisplayFrame(bytes, width, height, stride);
    }

    private async Task CaptureAsync(
        IDisplayCaptureSession? session,
        ChannelWriter<AmbientCaptureFrame> writer,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;
        var retries = 0;
        var previousWidth = 0;
        var previousHeight = 0;
        var lastReadCompleted = 0L;
        var cooldown = TimeSpan.Zero;
        var lastSlowLog = 0L;
        var captureInterval = CaptureInterval;
        var hasSessionFrame = false;
        var lastFrameActivity = _readCaptureActivity();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                RawDisplayFrame raw;
                try
                {
                    session ??= await _openSession(cancellationToken).ConfigureAwait(false);
                    if (lastReadCompleted != 0)
                    {
                        var remaining = cooldown - Stopwatch.GetElapsedTime(lastReadCompleted);
                        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
                    }
                    var readStarted = Stopwatch.GetTimestamp();
                    raw = await ReadSessionFrameAsync(
                        session, hasSessionFrame, lastFrameActivity, cancellationToken).ConfigureAwait(false);
                    lastReadCompleted = Stopwatch.GetTimestamp();
                    var elapsed = Stopwatch.GetElapsedTime(readStarted, lastReadCompleted);
                    captureInterval = NextCaptureInterval(captureInterval, raw.ReadbackDuration);
                    session.SetCaptureInterval(captureInterval);
                    // A long wait for desktop activity needs no backoff. GPU work, however, must
                    // always leave an idle period even when it exceeded the maximum interval.
                    cooldown = captureInterval - elapsed;
                    if (raw.ReadbackDuration >= CaptureInterval)
                        cooldown = captureInterval;
                    var readbackMilliseconds = raw.ReadbackDuration.TotalMilliseconds;
                    var wait = raw.FrameWaitDuration > TimeSpan.Zero
                        ? raw.FrameWaitDuration
                        : TimeSpan.FromMilliseconds(Math.Max(0, elapsed.TotalMilliseconds - readbackMilliseconds));
                    if ((readbackMilliseconds > 33 || wait.TotalMilliseconds > 150) &&
                        (lastSlowLog == 0 || Stopwatch.GetElapsedTime(lastSlowLog).TotalSeconds >= 5))
                    {
                        _log?.TryWrite("ambient-capture",
                            $"Slow capture read: {elapsed.TotalMilliseconds:0} ms at {raw.Width}x{raw.Height}; " +
                            $"wait={wait.TotalMilliseconds:0} ms, readback={readbackMilliseconds:0} ms, " +
                            $"interval={captureInterval.TotalMilliseconds:0} ms, " +
                            $"path={raw.CapturePath ?? session.GetType().Name}.");
                        lastSlowLog = Stopwatch.GetTimestamp();
                    }
                    hasSessionFrame = true;
                    lastFrameActivity = _readCaptureActivity();
                }
                catch (Exception exception) when (
                    !cancellationToken.IsCancellationRequested && IsTransientCaptureFailure(exception))
                {
                    if (retries == 0)
                        _log?.TryWrite("ambient-capture", $"Capture interrupted; retaining last frame and reopening: {exception}");
                    if (session is not null)
                    {
                        var interrupted = session;
                        session = null;
                        await interrupted.DisposeAsync().ConfigureAwait(false);
                    }
                    hasSessionFrame = false;
                    retries = Math.Min(retries + 1, 4);
                    await Task.Delay(500 * retries, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (retries != 0 || raw.Width != previousWidth || raw.Height != previousHeight)
                {
                    _log?.TryWrite("ambient-capture",
                        $"{(retries == 0 ? "Frame size" : "Capture recovered")}: {raw.Width}x{raw.Height}; backend={session.GetType().Name}");
                    retries = 0;
                    previousWidth = raw.Width;
                    previousHeight = raw.Height;
                }
                var bounds = CaptureRegion.ToPixelBounds(raw.Width, raw.Height);
                var edgeBand = Math.Clamp(
                    (int)Math.Ceiling(Math.Min(bounds.Width, bounds.Height) * _edgeBandFraction),
                    1,
                    Math.Min(bounds.Width, bounds.Height));
                var frame = ReduceEdgeBand(
                    raw.Bgra,
                    raw.Width,
                    raw.Height,
                    raw.Stride,
                    bounds.X,
                    bounds.Y,
                    bounds.Width,
                    bounds.Height,
                    edgeBand);
                writer.TryWrite(frame with
                {
                    ScreenPixels = Array.AsReadOnly(ReduceScreen(
                        raw.Bgra,
                        raw.Width,
                        raw.Height,
                        raw.Stride,
                        bounds.X,
                        bounds.Y,
                        bounds.Width,
                        bounds.Height,
                        ScreenSampleColumns,
                        ScreenSampleRows)),
                    ScreenWidth = ScreenSampleColumns,
                    ScreenHeight = ScreenSampleRows,
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
            _log?.TryWrite("ambient-capture", $"Capture stopped: {exception}");
        }
        finally
        {
            try
            {
                if (session is not null)
                    await session.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception disposeException)
            {
                failure = failure is null
                    ? disposeException
                    : new AggregateException(failure, disposeException);
            }
            finally
            {
                writer.TryComplete(failure);
            }
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static bool IsTransientCaptureFailure(Exception exception) => exception is
        AmbientCaptureException { Failure: AmbientCaptureFailure.TopologyUnavailable or AmbientCaptureFailure.CaptureFailed }
        or COMException { HResult: not unchecked((int)0x80070005) };

    private async Task StopCoreAsync()
    {
        Task? worker;
        CancellationTokenSource? stop;
        lock (_lifecycleGate)
        {
            worker = _worker;
            stop = _stop;
            stop?.Cancel();
        }

        try
        {
            if (worker is not null)
            {
                try
                {
                    await worker.ConfigureAwait(false);
                }
                catch (Exception) when (worker.IsFaulted)
                {
                    // The failure already surfaced through ReadFrameAsync; a
                    // stop must still clear the worker so capture can restart.
                }
            }
        }
        finally
        {
            lock (_lifecycleGate)
            {
                if (ReferenceEquals(_worker, worker))
                {
                    _worker = null;
                    _stop = null;
                    stop?.Dispose();
                }
            }
        }
    }

    private static Channel<AmbientCaptureFrame> CreateFrameChannel() =>
        Channel.CreateBounded<AmbientCaptureFrame>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

    private static async ValueTask<AmbientCaptureFrame> FaultedFrameAsync(Task worker)
    {
        await worker.ConfigureAwait(false);
        throw new InvalidOperationException("Display capture has stopped.");
    }


    [ComImport, System.Runtime.InteropServices.Guid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out nint value, out uint capacity);
    }

    private sealed class WindowsGraphicsCaptureSession : IDisplayCaptureSession
    {
        private const int FramePoolCapacity = 3;
        private const string GraphicsCaptureItemRuntimeClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
        private const uint D3d11CreateDeviceBgraSupport = 0x20;
        private const uint D3d11SdkVersion = 7;
        private const int D3dDriverTypeUnknown = 0;
        private const int D3dDriverTypeHardware = 1;
        private static readonly Guid GraphicsCaptureItemInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        private static readonly Guid GraphicsCaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid DxgiDeviceId = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
        private static readonly bool SupportsMinUpdateInterval = ApiInformation.IsPropertyPresent(
            "Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval");
        private readonly IDirect3DDevice _device;
        private readonly GraphicsCaptureItem _item;
        private readonly Direct3D11CaptureFramePool _framePool;
        private readonly GraphicsCaptureSession _session;
        private readonly DisplayFrameReadback _readback;
        private readonly Func<Direct3D11CaptureFrame?> _takeNextFrame;
        private readonly Channel<byte> _arrivals = Channel.CreateBounded<byte>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
        private global::Windows.Graphics.SizeInt32 _size;
        private TimeSpan _captureInterval = CaptureInterval;
        private int _disposed;

        private WindowsGraphicsCaptureSession(
            IDirect3DDevice device,
            GraphicsCaptureItem item,
            Direct3D11CaptureFramePool framePool,
            GraphicsCaptureSession session)
        {
            _device = device;
            _item = item;
            _framePool = framePool;
            _session = session;
            _readback = new DisplayFrameReadback(device);
            _takeNextFrame = framePool.TryGetNextFrame;
            _size = item.Size;
            _framePool.FrameArrived += OnFrameArrived;
            _item.Closed += OnItemClosed;
        }

        internal static async ValueTask<IDisplayCaptureSession> OpenInternalDisplayAsync(
            CancellationToken cancellationToken)
        {
            var sourceName = ResolveInternalDisplaySourceName();
            var duplicated = DxgiDesktopCaptureSession.TryOpen(sourceName);
            if (duplicated is not null) return duplicated;

            // Windows Graphics Capture shares its frame pool with DWM. Some Intel
            // systems reject Desktop Duplication and then periodically stall the
            // compositor while WGC waits for a frame. Prefer the desktop copy path
            // when duplication is unavailable; WGC remains the fallback when the
            // display cannot be copied directly.
            try
            {
                var copied = new GdiDesktopCaptureSession(sourceName);
                LocalDiagnosticLog.Default.TryWrite(
                    "ambient-capture",
                    $"Capture path: gdi-desktop-copy for {sourceName}; " +
                    "selected after Desktop Duplication was unavailable.");
                return copied;
            }
            catch (Exception copyError) when (
                copyError is AmbientCaptureException or Win32Exception or InvalidOperationException)
            {
                LocalDiagnosticLog.Default.TryWrite(
                    "ambient-capture",
                    $"Desktop copy unavailable for {sourceName}: {copyError.Message}; " +
                    "falling back to Windows Graphics Capture.");
            }

            var borderless = false;
            if (ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess") &&
                ApiInformation.IsPropertyPresent(
                    "Windows.Graphics.Capture.GraphicsCaptureSession",
                    "IsBorderRequired"))
            {
                try
                {
                    borderless = await GraphicsCaptureAccess.RequestAccessAsync(
                            GraphicsCaptureAccessKind.Borderless)
                        .AsTask(cancellationToken)
                        .ConfigureAwait(false) == AppCapabilityAccessStatus.Allowed;
                }
                catch (Exception exception) when (
                    !cancellationToken.IsCancellationRequested &&
                    exception is COMException or UnauthorizedAccessException)
                {
                    // Windows keeps its capture border when borderless access is unavailable.
                }
            }

            try
            {
                return OpenInternalDisplay(borderless, sourceName);
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                exception is AmbientCaptureException or UnauthorizedAccessException)
            {
                try
                {
                    return new GdiDesktopCaptureSession(sourceName);
                }
                catch (Exception fallback) when (
                    fallback is AmbientCaptureException or Win32Exception or InvalidOperationException)
                {
                    throw new AmbientCaptureException(
                        AmbientCaptureFailure.CaptureFailed,
                        "Windows denied screen capture and the desktop copy fallback failed.",
                        new AggregateException(exception, fallback));
                }
            }
        }

        private static string ResolveInternalDisplaySourceName()
        {
            try
            {
                return new WindowsInternalDisplayController().ResolveSourceName();
            }
            catch (NoActiveInternalDisplayException)
            {
                // Desktops and clamshell laptops have no internal panel. Ambient
                // Awareness still has to sample something, so follow the primary
                // monitor instead of reporting that capture is unavailable.
                return ResolvePrimarySourceName();
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.TopologyUnavailable,
                    "Could not uniquely identify the current internal display.",
                    exception);
            }
        }

        private static IDisplayCaptureSession OpenInternalDisplay(bool borderless, string sourceName)
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.Unsupported,
                    "The current Windows version or graphics driver does not support Graphics Capture.");
            }

            var monitor = FindMonitor(sourceName);
            GraphicsCaptureItem item;
            try
            {
                item = CreateCaptureItem(monitor);
            }
            catch (COMException exception) when (exception.HResult == unchecked((int)0x80070005))
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.PermissionDenied,
                    "Windows denied internal display capture permission.",
                    exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                // CreateForMonitor reports E_ACCESSDENIED through CreateForMonitor's
                // HRESULT path, which .NET maps to UnauthorizedAccessException.
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.PermissionDenied,
                    "Windows denied internal display capture permission.",
                    exception);
            }
            catch (COMException exception)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.CaptureFailed,
                    "Windows could not create an internal display capture item.",
                    exception);
            }

            IDirect3DDevice? device = null;
            Direct3D11CaptureFramePool? framePool = null;
            GraphicsCaptureSession? session = null;
            var itemOwnedByResult = false;
            try
            {
                using var adapter = DisplayAdapterSelector.FindForDisplay(sourceName);
                LocalDiagnosticLog.Default.TryWrite(
                    "ambient-capture",
                    adapter is null
                        ? $"Capture adapter: default (no DXGI output matched {sourceName})."
                        : $"Capture adapter: {adapter.Description} for {adapter.OutputDeviceName}; " +
                          $"selection={(adapter.MatchedDisplay ? "display-match" : "attached-output-fallback")}.");
                device = CreateDirect3DDevice(adapter?.Adapter ?? 0);
                framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    device,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    FramePoolCapacity,
                    item.Size);
                session = framePool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = false;
                if (SupportsMinUpdateInterval)
                {
                    // Throttle the producer too: delaying reads alone still captures at the display refresh rate.
                    session.MinUpdateInterval = CaptureInterval;
                }
                if (borderless)
                {
                    try
                    {
                        session.IsBorderRequired = false;
                    }
                    catch (Exception exception) when (
                        exception is COMException or UnauthorizedAccessException)
                    {
                        // Permission can change between the access request and session creation.
                    }
                }
                var result = new WindowsGraphicsCaptureSession(device, item, framePool, session);
                itemOwnedByResult = true;
                device = null;
                framePool = null;
                session = null;
                try
                {
                    var minInterval = SupportsMinUpdateInterval
                        ? $"{CaptureInterval.TotalMilliseconds:0} ms"
                        : "unsupported";
                    LocalDiagnosticLog.Default.TryWrite(
                        "ambient-capture",
                        $"Windows Graphics Capture config: pool={FramePoolCapacity}; " +
                        $"minUpdateInterval={minInterval}; borderless={borderless}.");
                    result._session.StartCapture();
                    return result;
                }
                catch
                {
                    result.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    throw;
                }
            }
            catch (AmbientCaptureException)
            {
                throw;
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.CaptureFailed,
                    "Windows could not start internal display capture.",
                    exception);
            }
            finally
            {
                session?.Dispose();
                framePool?.Dispose();
                if (device is not null) ReleaseWinRtObject(device);
                if (!itemOwnedByResult)
                {
                    ReleaseWinRtObject(item);
                }
            }
        }

        public async ValueTask<RawDisplayFrame> ReadFrameAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var frameWaitStarted = Stopwatch.GetTimestamp();
            while (true)
            {
                try
                {
                    _ = await _arrivals.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelClosedException exception)
                {
                    throw new AmbientCaptureException(
                        AmbientCaptureFailure.TopologyUnavailable,
                        "Internal display capture closed because the display topology changed.",
                        exception.InnerException ?? exception);
                }

                var latest = DisplayCaptureFrameDrain.TakeLatest(_takeNextFrame, FramePoolCapacity);
                if (latest is null)
                {
                    continue;
                }
                var frameWait = Stopwatch.GetElapsedTime(frameWaitStarted);

                global::Windows.Graphics.SizeInt32 contentSize;
                IDirect3DSurface? surface = null;
                DisplayGpuReadback? pending = null;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    contentSize = latest.ContentSize;
                    if (contentSize.Width <= 0 || contentSize.Height <= 0)
                    {
                        throw new AmbientCaptureException(
                            AmbientCaptureFailure.TopologyUnavailable,
                            "The display is changing capture dimensions.");
                    }
                    if (contentSize.Width == _size.Width && contentSize.Height == _size.Height)
                    {
                        surface = latest.Surface;
                        pending = _readback.TrySubmit(surface, contentSize.Width, contentSize.Height);
                        if (pending is null)
                        {
                            var media = await _readback.ReadMediaAsync(
                                surface, contentSize.Width, contentSize.Height, cancellationToken)
                                .ConfigureAwait(false);
                            return media with
                            {
                                FrameWaitDuration = frameWait,
                                CapturePath = "wgc-media",
                            };
                        }
                        await pending.WaitForGpuAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is COMException or SharpGen.Runtime.SharpGenException)
                {
                    throw new AmbientCaptureException(
                        exception.HResult == unchecked((int)0x80070005)
                            ? AmbientCaptureFailure.PermissionDenied
                            : AmbientCaptureFailure.CaptureFailed,
                        "Failed to read an internal display capture frame.",
                        exception);
                }
                finally
                {
                    surface?.Dispose();
                    latest.Dispose();
                }
                if (pending is not null)
                {
                    try
                    {
                        var raw = await pending.FinishReadback(cancellationToken).ConfigureAwait(false);
                        return raw with
                        {
                            FrameWaitDuration = frameWait,
                            CapturePath = "wgc-gpu",
                        };
                    }
                    catch (Exception exception) when (exception is COMException or SharpGen.Runtime.SharpGenException)
                    {
                        throw new AmbientCaptureException(
                            exception.HResult == unchecked((int)0x80070005)
                                ? AmbientCaptureFailure.PermissionDenied
                                : AmbientCaptureFailure.CaptureFailed,
                            "Failed to map an internal display capture frame.",
                            exception);
                    }
                }
                // A transition frame still owns an old-size surface; release it before recreating the pool.
                _framePool.Recreate(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, FramePoolCapacity, contentSize);
                _size = contentSize;
            }
        }

        public void SetCaptureInterval(TimeSpan interval)
        {
            if (!SupportsMinUpdateInterval || interval == _captureInterval) return;
            _session.MinUpdateInterval = interval;
            _captureInterval = interval;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _framePool.FrameArrived -= OnFrameArrived;
                _item.Closed -= OnItemClosed;
                _arrivals.Writer.TryComplete();
                _session.Dispose();
                _framePool.Dispose();
                _readback.Dispose();
                ReleaseWinRtObject(_item);
                ReleaseWinRtObject(_device);
            }
            return ValueTask.CompletedTask;
        }

        private const uint MonitorInfoPrimary = 0x00000001;

        /// <summary>
        /// Fallback capture source when the machine has no active internal panel.
        /// </summary>
        private static string ResolvePrimarySourceName()
        {
            string? primary = null;
            // A callback that returns false ends the enumeration, which also makes
            // EnumDisplayMonitors report false, so only the found name matters here.
            _ = EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MonitorInfoEx
                {
                    Size = checked((uint)Marshal.SizeOf<MonitorInfoEx>()),
                    DeviceName = string.Empty,
                };
                if (GetMonitorInfo(monitor, ref info) && (info.Flags & MonitorInfoPrimary) != 0)
                {
                    primary = info.DeviceName.TrimEnd('\0');
                    return false;
                }

                return true;
            }, 0);
            if (primary is null)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.TopologyUnavailable,
                    "Windows did not report a primary monitor to capture.");
            }

            return primary;
        }

        private static nint FindMonitor(string sourceName)        {
            var matches = new List<nint>();
            if (!EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MonitorInfoEx
                {
                    Size = checked((uint)Marshal.SizeOf<MonitorInfoEx>()),
                    DeviceName = string.Empty,
                };
                if (GetMonitorInfo(monitor, ref info) &&
                    StringComparer.OrdinalIgnoreCase.Equals(info.DeviceName.TrimEnd('\0'), sourceName))
                {
                    matches.Add(monitor);
                }
                return true;
            }, 0))
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.TopologyUnavailable,
                    "Windows could not enumerate displays.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
            if (matches.Count != 1)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.TopologyUnavailable,
                    matches.Count == 0
                        ? "No HMONITOR was found for the internal display."
                        : "The internal display maps to multiple HMONITOR handles.");
            }
            return matches[0];
        }

        private static GraphicsCaptureItem CreateCaptureItem(nint monitor)
        {
            using var factory = WinRT.ActivationFactory.Get(
                GraphicsCaptureItemRuntimeClass,
                GraphicsCaptureItemInteropId);
            var vtable = Marshal.ReadIntPtr(factory.ThisPtr);
            var createForMonitor = Marshal.GetDelegateForFunctionPointer<CreateForMonitorDelegate>(
                Marshal.ReadIntPtr(vtable, IntPtr.Size * 4));
            var itemId = GraphicsCaptureItemId;
            ThrowIfFailed(createForMonitor(factory.ThisPtr, monitor, ref itemId, out var itemPointer));
            try
            {
                return GraphicsCaptureItem.FromAbi(itemPointer);
            }
            finally
            {
                _ = Marshal.Release(itemPointer);
            }
        }

        private static IDirect3DDevice CreateDirect3DDevice(nint adapter)
        {
            ThrowIfFailed(D3D11CreateDevice(
                adapter,
                adapter != 0 ? D3dDriverTypeUnknown : D3dDriverTypeHardware,
                0,
                D3d11CreateDeviceBgraSupport,
                0,
                0,
                D3d11SdkVersion,
                out var device,
                out _,
                out var context));
            nint dxgiDevice = 0;
            nint inspectable = 0;
            try
            {
                var dxgiDeviceId = DxgiDeviceId;
                ThrowIfFailed(Marshal.QueryInterface(device, in dxgiDeviceId, out dxgiDevice));
                ThrowIfFailed(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectable));
                return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            }
            finally
            {
                if (inspectable != 0)
                {
                    _ = Marshal.Release(inspectable);
                }
                if (dxgiDevice != 0)
                {
                    _ = Marshal.Release(dxgiDevice);
                }
                if (context != 0)
                {
                    _ = Marshal.Release(context);
                }
                if (device != 0)
                {
                    _ = Marshal.Release(device);
                }
            }
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args) =>
            _arrivals.Writer.TryWrite(0);

        private void OnItemClosed(GraphicsCaptureItem sender, object args) =>
            _arrivals.Writer.TryComplete(new AmbientCaptureException(
                AmbientCaptureFailure.TopologyUnavailable,
                "The display capture item has closed."));

        private static void ThrowIfFailed(int result)
        {
            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }
        }

        private static void ReleaseWinRtObject(object value)
        {
            if (value is global::WinRT.IWinRTObject winrtObject)
            {
                winrtObject.NativeObject.Dispose();
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateForMonitorDelegate(
            nint @this,
            nint monitor,
            ref Guid iid,
            out nint item);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool MonitorEnumCallback(
            nint monitor,
            nint deviceContext,
            nint rectangle,
            nint data);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public uint Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(
            nint deviceContext,
            nint clip,
            MonitorEnumCallback callback,
            nint data);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(
            nint adapter,
            int driverType,
            nint software,
            uint flags,
            nint featureLevels,
            uint featureLevelCount,
            uint sdkVersion,
            out nint device,
            out int featureLevel,
            out nint immediateContext);

        [DllImport("d3d11.dll")]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(
            nint dxgiDevice,
            out nint graphicsDevice);
    }

}
