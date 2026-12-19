using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Desktop copy capture for systems where Graphics Capture is unavailable or
/// denied. It samples the primary monitor at 25 fps through a scaled DIB
/// section, which is enough resolution for a handful of LED zones.
/// </summary>
internal sealed class GdiDesktopCaptureSession : IDisplayCaptureSession
{
    private const uint Srccopy = 0x00CC0020;
    // CAPTUREBLT must stay off: it pulls layered windows into the copy and makes
    // the screen cursor flicker on every captured frame.
    private const int Halftone = 4;
    private const uint DibRgbColors = 0;
    private readonly nint _screen;
    private readonly nint _memory;
    private readonly nint _bitmap;
    private readonly nint _previousBitmap;
    private readonly nint _bits;
    private readonly int _width;
    private readonly int _height;
    private readonly int _stride;
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly byte[] _pixels;
    private readonly bool _ownsScreenDc;
    private bool _disposed;

    internal GdiDesktopCaptureSession(string? sourceName = null)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            _screen = GetDC(0);
        }
        else
        {
            _screen = CreateDC("DISPLAY", sourceName, null, 0);
            _ownsScreenDc = true;
        }
        if (_screen == 0)
        {
            throw new AmbientCaptureException(
                AmbientCaptureFailure.CaptureFailed,
                "Windows did not provide a screen device context.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        _sourceWidth = GetDeviceCaps(_screen, HorzRes);
        _sourceHeight = GetDeviceCaps(_screen, VertRes);
        if (_sourceWidth <= 0 || _sourceHeight <= 0)
        {
            _sourceWidth = GetSystemMetrics(SystemMetricCxScreen);
            _sourceHeight = GetSystemMetrics(SystemMetricCyScreen);
        }
        if (_sourceWidth <= 0 || _sourceHeight <= 0)
        {
            Release();
            throw new AmbientCaptureException(
                AmbientCaptureFailure.TopologyUnavailable,
                "Windows did not report a primary display size to capture.");
        }

        // Match the GPU readback path's working size so the fallback does not
        // trade a DWM wait for a much larger CPU reduction.
        (_width, _height) = DisplayFrameReadback.SampleSize(
            _sourceWidth,
            _sourceHeight,
            WindowsDisplayCaptureAdapter.ScreenSampleColumns * 8,
            WindowsDisplayCaptureAdapter.ScreenSampleRows * 8);
        _stride = checked(_width * 4);
        _pixels = new byte[_stride * _height];

        _memory = CreateCompatibleDC(_screen);
        var header = new BitmapInfoHeader
        {
            Size = checked((uint)Marshal.SizeOf<BitmapInfoHeader>()),
            Width = _width,
            Height = -_height,
            Planes = 1,
            BitCount = 32,
            SizeImage = checked((uint)(_stride * _height)),
        };
        _bitmap = CreateDIBSection(_screen, ref header, DibRgbColors, out _bits, 0, 0);
        if (_memory == 0 || _bitmap == 0 || _bits == 0)
        {
            var error = Marshal.GetLastWin32Error();
            Release();
            throw new AmbientCaptureException(
                AmbientCaptureFailure.CaptureFailed,
                "Windows could not allocate the desktop copy buffer.",
                new Win32Exception(error));
        }

        _previousBitmap = SelectObject(_memory, _bitmap);
        SetStretchBltMode(_memory, Halftone);
    }

    public async ValueTask<RawDisplayFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (GetDeviceCaps(_screen, HorzRes) != _sourceWidth ||
            GetDeviceCaps(_screen, VertRes) != _sourceHeight)
        {
            throw new AmbientCaptureException(
                AmbientCaptureFailure.TopologyUnavailable,
                "The desktop capture dimensions changed; the capture buffers must be recreated.");
        }
        var readbackStarted = Stopwatch.GetTimestamp();
        if (!StretchBlt(
                _memory,
                0,
                0,
                _width,
                _height,
                _screen,
                0,
                0,
                _sourceWidth,
                _sourceHeight,
                Srccopy))
        {
            throw new AmbientCaptureException(
                AmbientCaptureFailure.CaptureFailed,
                "Windows refused to copy the desktop for Ambient Awareness.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        Marshal.Copy(_bits, _pixels, 0, _pixels.Length);
        var readbackDuration = Stopwatch.GetElapsedTime(readbackStarted);
        await Task.Delay(WindowsDisplayCaptureAdapter.CaptureInterval, cancellationToken).ConfigureAwait(false);
        return new RawDisplayFrame(_pixels, _width, _height, _stride)
        {
            ReadbackDuration = readbackDuration,
            CapturePath = "gdi",
        };
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            Release();
        }

        return ValueTask.CompletedTask;
    }

    private void Release()
    {
        if (_previousBitmap != 0 && _memory != 0)
        {
            _ = SelectObject(_memory, _previousBitmap);
        }

        if (_bitmap != 0) _ = DeleteObject(_bitmap);
        if (_memory != 0) _ = DeleteDC(_memory);
        if (_screen != 0)
        {
            if (_ownsScreenDc) _ = DeleteDC(_screen);
            else _ = ReleaseDC(0, _screen);
        }
    }

    private const int HorzRes = 8;
    private const int VertRes = 10;
    private const int SystemMetricCxScreen = 0;
    private const int SystemMetricCyScreen = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDC(string? driver, string? device, string? output, nint initData);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(nint deviceContext, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int DeleteDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(
        nint deviceContext,
        ref BitmapInfoHeader header,
        uint usage,
        out nint bits,
        nint section,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint deviceContext, nint graphicsObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int DeleteObject(nint graphicsObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SetStretchBltMode(nint deviceContext, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(
        nint destination,
        int destinationX,
        int destinationY,
        int destinationWidth,
        int destinationHeight,
        nint source,
        int sourceX,
        int sourceY,
        int sourceWidth,
        int sourceHeight,
        uint operation);
}
