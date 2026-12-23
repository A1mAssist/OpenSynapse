using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Diagnostics;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Reads the compositor output directly through DXGI Desktop Duplication. Unlike
/// Windows Graphics Capture there is no producer frame pool shared with DWM, and
/// the duplicated frame is returned as soon as our small GPU downscale finishes.
/// </summary>
internal sealed class DxgiDesktopCaptureSession : IDisplayCaptureSession
{
    private const uint AcquireTimeoutMilliseconds = 100;
    private readonly IDirect3DDevice _device;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly DisplayFrameReadback _readback;
    private readonly int _width;
    private readonly int _height;
    private int _disposed;

    private DxgiDesktopCaptureSession(
        IDirect3DDevice device,
        IDXGIOutputDuplication duplication,
        int width,
        int height)
    {
        _device = device;
        _duplication = duplication;
        _readback = new DisplayFrameReadback(device);
        _width = width;
        _height = height;
    }

    internal static DxgiDesktopCaptureSession? TryOpen(
        string sourceName,
        LocalDiagnosticLog? log = null,
        CancellationToken cancellationToken = default)
    {
        var diagnostics = log ?? LocalDiagnosticLog.Default;
        IDXGIAdapter1? adapter = null;
        IDXGIOutput? output = null;
        ID3D11Device? gpuDevice = null;
        ID3D11DeviceContext? context = null;
        IDirect3DDevice? projectedDevice = null;
        IDXGIOutputDuplication? duplication = null;
        var adapterName = string.Empty;
        try
        {
            var found = FindOutput(sourceName);
            if (found is null)
                throw new NotSupportedException(
                    $"No DXGI output matched the capture display {sourceName}.");
            adapter = found.Value.Adapter;
            output = found.Value.Output;
            cancellationToken.ThrowIfCancellationRequested();
            adapterName = adapter.Description1.Description;

            var createResult = D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                null!,
                out gpuDevice,
                out context);
            createResult.CheckError();
            cancellationToken.ThrowIfCancellationRequested();

            using var dxgiDevice = gpuDevice.QueryInterface<IDXGIDevice>();
            var priority = 0;
            try
            {
                var priorityResult = dxgiDevice.SetGPUThreadPriority(-2);
                if (priorityResult.Success) priority = -2;
            }
            catch (SharpGenException)
            {
                // Some drivers reject GPU thread priority changes; capture still works.
            }

            projectedDevice = CreateProjectedDevice(dxgiDevice.NativePointer);
            using var output5 = output.QueryInterfaceOrNull<IDXGIOutput5>();
            if (output5 is not null)
            {
                try
                {
                    duplication = output5.DuplicateOutput1(
                        dxgiDevice,
                        0,
                        new[] { Format.B8G8R8A8_UNorm });
                }
                catch (SharpGenException)
                {
                    // Some virtual/legacy outputs reject DuplicateOutput1's format list
                    // but still support the classic DuplicateOutput path.
                }
            }
            if (duplication is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                duplication = output1.DuplicateOutput(dxgiDevice);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var mode = duplication.Description.ModeDescription;
            if (mode.Width == 0 || mode.Height == 0)
                throw new NotSupportedException("Desktop Duplication reported invalid display dimensions.");

            var result = new DxgiDesktopCaptureSession(
                projectedDevice,
                duplication,
                checked((int)mode.Width),
                checked((int)mode.Height));
            diagnostics.TryWrite(
                "ambient-capture",
                $"Capture path: dxgi-desktop-duplication; adapter={adapterName}; " +
                $"output={sourceName}; size={result._width}x{result._height}; " +
                $"gpuPriority={priority}.");
            projectedDevice = null;
            duplication = null;
            return result;
        }
        catch (Exception exception) when (
            exception is SharpGenException or COMException or UnauthorizedAccessException or
                NotSupportedException or InvalidCastException or InvalidOperationException or
                DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = string.IsNullOrEmpty(adapterName) ? sourceName : $"{adapterName} / {sourceName}";
            diagnostics.TryWrite(
                "ambient-capture",
                $"Desktop Duplication unavailable on {target} ({exception.GetType().Name}: {exception.Message}); " +
                "trying desktop copy.");
            return null;
        }
        finally
        {
            duplication?.Dispose();
            projectedDevice?.Dispose();
            context?.Dispose();
            gpuDevice?.Dispose();
            output?.Dispose();
            adapter?.Dispose();
        }
    }

    public async ValueTask<RawDisplayFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var frameWaitStarted = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IDXGIResource? resource = null;
            SharpGen.Runtime.Result acquire;
            try
            {
                acquire = _duplication.AcquireNextFrame(
                    AcquireTimeoutMilliseconds,
                    out _,
                    out resource);
            }
            catch (Exception exception) when (exception is SharpGenException or COMException)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.CaptureFailed,
                    "Failed to acquire a desktop duplication frame.",
                    exception);
            }

            if (acquire.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
            {
                resource?.Dispose();
                await Task.Delay(4, cancellationToken).ConfigureAwait(false);
                frameWaitStarted = Stopwatch.GetTimestamp();
                continue;
            }
            if (acquire.Code == Vortice.DXGI.ResultCode.AccessLost.Code)
            {
                resource?.Dispose();
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.TopologyUnavailable,
                    "Desktop Duplication access was lost; reopening capture.");
            }
            if (acquire.Failure)
            {
                resource?.Dispose();
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.CaptureFailed,
                    $"Desktop Duplication failed to provide a frame: {acquire.Description}",
                    new SharpGenException(acquire));
            }
            if (resource is null)
            {
                _ = _duplication.ReleaseFrame();
                frameWaitStarted = Stopwatch.GetTimestamp();
                continue;
            }
            var frameWait = Stopwatch.GetElapsedTime(frameWaitStarted);

            ID3D11Texture2D? source = null;
            DisplayGpuReadback? pending = null;
            try
            {
                source = resource.QueryInterface<ID3D11Texture2D>();
                var description = source.Description;
                if (description.Width != (uint)_width || description.Height != (uint)_height)
                    throw new AmbientCaptureException(
                        AmbientCaptureFailure.TopologyUnavailable,
                        "Desktop Duplication dimensions changed; reopening capture.");

                using var surface = CreateProjectedSurface(source);
                if (description.Format == Format.B8G8R8A8_UNorm)
                    pending = _readback.TrySubmit(surface, _width, _height);
                if (pending is null)
                {
                    var media = await _readback.ReadMediaAsync(
                        surface,
                        _width,
                        _height,
                        cancellationToken).ConfigureAwait(false);
                    return media with
                    {
                        FrameWaitDuration = frameWait,
                        CapturePath = "dxgi-dup-media",
                    };
                }

                await pending.WaitForGpuAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is SharpGenException or COMException)
            {
                throw new AmbientCaptureException(
                    AmbientCaptureFailure.CaptureFailed,
                    "Failed to read a duplicated desktop frame.",
                    exception);
            }
            finally
            {
                source?.Dispose();
                resource.Dispose();
                _ = _duplication.ReleaseFrame();
            }

            if (pending is not null)
            {
                try
                {
                    var raw = await pending.FinishReadback(cancellationToken).ConfigureAwait(false);
                    return raw with
                    {
                        FrameWaitDuration = frameWait,
                        CapturePath = "dxgi-dup-gpu",
                    };
                }
                catch (Exception exception) when (exception is SharpGenException or COMException)
                {
                    throw new AmbientCaptureException(
                        AmbientCaptureFailure.CaptureFailed,
                        "Failed to map a duplicated desktop frame.",
                        exception);
                }
            }
        }
    }

    public void SetCaptureInterval(TimeSpan interval)
    {
        // The capture worker applies the interval as cooldown between acquisitions.
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _duplication.Dispose();
            _readback.Dispose();
            if (_device is WinRT.IWinRTObject winrt)
                winrt.NativeObject.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    private static (IDXGIAdapter1 Adapter, IDXGIOutput Output)? FindOutput(string sourceName)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint adapterIndex = 0; ; adapterIndex++)
        {
            var adapterResult = factory.EnumAdapters1(adapterIndex, out var adapter);
            if (adapterResult.Code == Vortice.DXGI.ResultCode.NotFound.Code) break;
            adapterResult.CheckError();
            try
            {
                for (uint outputIndex = 0; ; outputIndex++)
                {
                    var outputResult = adapter.EnumOutputs(outputIndex, out var output);
                    if (outputResult.Code == Vortice.DXGI.ResultCode.NotFound.Code) break;
                    outputResult.CheckError();
                    try
                    {
                        if (DisplayAdapterSelector.IsSameDisplayDevice(
                                output.Description.DeviceName,
                                sourceName))
                        {
                            return (adapter, output);
                        }
                    }
                    catch
                    {
                        output.Dispose();
                        throw;
                    }
                    output.Dispose();
                }
            }
            catch
            {
                adapter.Dispose();
                throw;
            }
            adapter.Dispose();
        }
        return null;
    }

    private static IDirect3DDevice CreateProjectedDevice(nint dxgiDevice)
    {
        ThrowIfFailed(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable));
        try
        {
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != 0) _ = Marshal.Release(inspectable);
        }
    }

    private static IDirect3DSurface CreateProjectedSurface(ID3D11Texture2D texture)
    {
        using var dxgiSurface = texture.QueryInterface<IDXGISurface>();
        ThrowIfFailed(CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface.NativePointer, out var inspectable));
        try
        {
            return WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != 0) _ = Marshal.Release(inspectable);
        }
    }

    private static void ThrowIfFailed(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint inspectable);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(nint dxgiSurface, out nint inspectable);
}
