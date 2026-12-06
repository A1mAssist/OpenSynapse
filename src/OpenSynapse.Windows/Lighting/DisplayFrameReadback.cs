using System.Diagnostics;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media;

namespace OpenSynapse.Windows.Lighting;

/// <summary>Downscales on the capture device before transferring pixels to the CPU.</summary>
internal sealed class DisplayFrameReadback(IDirect3DDevice device) : IDisposable
{
    private VideoFrame? _scaled;
    private VideoFrame? _readback;
    private byte[]? _pixels;
    private (int Width, int Height) _size;
    private bool _disposed;

    internal static (int Width, int Height) SampleSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var scale = Math.Min(1d, Math.Min(640d / width, 360d / height));
        return (Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    // Reads are serialized by the capture worker, which also drains cancellation before disposal.
    internal async ValueTask<RawDisplayFrame> ReadAsync(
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
        _scaled?.Dispose();
        _readback?.Dispose();
        _scaled = null;
        _readback = null;
        _pixels = null;
    }
}
