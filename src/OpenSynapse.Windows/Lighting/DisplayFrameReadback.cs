using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Diagnostics;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media;

namespace OpenSynapse.Windows.Lighting;

/// <summary>Downscales on the capture device before transferring pixels to the CPU.</summary>
internal sealed class DisplayFrameReadback(IDirect3DDevice device) : IDisposable
{
    private DisplayGpuReadback? _gpu;
    private bool _useMedia;
    private VideoFrame? _scaled;
    private VideoFrame? _readback;
    private byte[]? _pixels;
    private (int Width, int Height) _size;
    private bool _disposed;

    internal static (int Width, int Height) SampleSize(int width, int height, int columns = 640, int rows = 360)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var scale = Math.Min(1d, Math.Min((double)columns / width, (double)rows / height));
        return (Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    // Submit synchronously while the frame belongs to us. Once the GPU has consumed the
    // source texture, the session can return the capture frame before the CPU Map pass.
    internal DisplayGpuReadback? TrySubmit(IDirect3DSurface surface, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_useMedia) return null;
        var initializing = _gpu is null;
        DisplayGpuReadback? created = null;
        try
        {
            using var source = NativeInterface<ID3D11Texture2D>(surface);
            var description = source.Description;
            if (description.Width != width || description.Height != height ||
                description.Format != Vortice.DXGI.Format.B8G8R8A8_UNorm ||
                description.Usage != ResourceUsage.Default)
                throw new NotSupportedException("The capture surface cannot be sampled directly.");
            if (!description.BindFlags.HasFlag(BindFlags.ShaderResource))
                throw new NotSupportedException(
                    "The capture surface does not expose shader resource binding; falling back without copying the full frame.");

            var gpu = _gpu ?? (created = new DisplayGpuReadback(NativeInterface<ID3D11Device>(device)));
            gpu.Submit(source, width, height);
            if (created is not null) _gpu = created;
            return gpu;
        }
        catch (Exception error) when (error is NotSupportedException or DllNotFoundException or
            EntryPointNotFoundException or InvalidCastException ||
            (initializing && error.HResult != unchecked((int)0x80070005) && error is SharpGenException or COMException))
        {
            // Interface queries and shader creation can fail before the constructor
            // returns. Failures after a working session started still trigger recovery.
            (created ?? _gpu)?.Dispose();
            _gpu = null;
            _useMedia = true;
            LocalDiagnosticLog.Default.TryWrite("ambient-capture", $"Using Windows Media readback: {error.Message}");
            return null;
        }
        catch
        {
            created?.Dispose();
            throw;
        }
    }

    private static T NativeInterface<T>(object projected) where T : ComObject
    {
        var native = ((WinRT.IWinRTObject)projected).NativeObject;
        var iid = typeof(IDirect3DDxgiInterfaceAccess).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native.ThisPtr, in iid, out var pointer));
        using var access = new IDirect3DDxgiInterfaceAccess(pointer);
        return access.GetInterface<T>();
    }

    internal async ValueTask<RawDisplayFrame> ReadMediaAsync(
        IDirect3DSurface surface, int width, int height, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var size = SampleSize(width, height);
        if (_readback is null || _size != size)
        {
            _scaled?.Dispose();
            _scaled = null;
            _readback?.Dispose();
            _readback = null;
            _pixels = null;
            _scaled = VideoFrame.CreateAsDirect3D11SurfaceBacked(
                DirectXPixelFormat.B8G8R8A8UIntNormalized, size.Width, size.Height, device);
            _readback = new VideoFrame(BitmapPixelFormat.Bgra8, size.Width, size.Height, BitmapAlphaMode.Ignore);
            _size = size;
        }

        var readbackStarted = Stopwatch.GetTimestamp();
        using var source = VideoFrame.CreateWithDirect3D11Surface(surface);
        await source.CopyToAsync(_scaled,
                new BitmapBounds { Width = (uint)width, Height = (uint)height },
                new BitmapBounds { Width = (uint)size.Width, Height = (uint)size.Height })
            .AsTask(cancellationToken).ConfigureAwait(false);
        await _scaled!.CopyToAsync(_readback).AsTask(cancellationToken).ConfigureAwait(false);
        var raw = WindowsDisplayCaptureAdapter.CopyPixels(
            _readback.SoftwareBitmap, size.Width, size.Height, _pixels);
        _pixels = raw.Bgra;
        return raw with { ReadbackDuration = Stopwatch.GetElapsedTime(readbackStarted) };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gpu?.Dispose();
        _scaled?.Dispose();
        _readback?.Dispose();
        _scaled = null;
        _readback = null;
        _pixels = null;
    }
}
