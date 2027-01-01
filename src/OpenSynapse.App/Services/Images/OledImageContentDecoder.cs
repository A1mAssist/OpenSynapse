using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal sealed record DecodedOledImage(
    byte[] RawBinary,
    int Frames,
    int? FrameIntervalMs,
    string Detail);

/// <summary>
/// One GIF frame as stored in the file: its own rectangle on the logical screen and
/// the disposal method from its graphic control extension.
/// </summary>
internal readonly record struct GifFrameRectangle(
    int Left,
    int Top,
    int Width,
    int Height,
    int DisposalMethod,
    int DelayHundredths);

/// <summary>
/// Logical-screen facts the compositor needs that WIC does not expose: the canvas
/// size, the background colour's luminance and each frame's rectangle and disposal.
/// </summary>
internal sealed record GifAnimationMetadata(
    int CanvasWidth,
    int CanvasHeight,
    byte BackgroundLuminance,
    IReadOnlyList<GifFrameRectangle> Frames);

/// <summary>
/// Decodes a still image or animated GIF through WIC (WinRT BitmapDecoder) and builds
/// the raw nibble-compressed payload for the 232x64 OLED canvas. A still image is
/// stretched to the canvas. A GIF is composited the way the original middleware does:
/// every frame is drawn onto a persistent canvas at its own rectangle, and the frame
/// timing is the average delay of all frames.
/// </summary>
internal static class OledImageContentDecoder
{
    private const uint MaximumInputBytes = 128u * 1024 * 1024;
    private const int RestoreToBackground = 2;
    private const int RestoreToPrevious = 3;
    private const int DefaultDelayHundredths = 10;

    internal static async Task<DecodedOledImage> DecodeAsync(
        StorageFile file,
        RazerOledImageKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        cancellationToken.ThrowIfCancellationRequested();
        var properties = await file.GetBasicPropertiesAsync();
        if (properties.Size > MaximumInputBytes)
            throw new InvalidDataException("Selected image exceeds the 128 MB input limit.");

        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var sourceFrames = decoder.FrameCount;
        var sourceWidth = decoder.PixelWidth;
        var sourceHeight = decoder.PixelHeight;
        if (sourceFrames == 0 || sourceWidth == 0 || sourceHeight == 0)
            throw new InvalidDataException("Selected image contains no decodable frames.");
        if (kind == RazerOledImageKind.Animation &&
            sourceFrames > RazerOledImageProtocol.MaxAnimationFrames)
        {
            throw new InvalidDataException(
                $"GIF has {sourceFrames} frames; the OLED animation limit is " +
                $"{RazerOledImageProtocol.MaxAnimationFrames}.");
        }

        var frameCount = kind == RazerOledImageKind.Animation
            ? (int)sourceFrames
            : 1;
        var metadata = kind == RazerOledImageKind.Animation
            ? await TryReadGifMetadataAsync(file, cancellationToken).ConfigureAwait(true)
            : null;
        var canvasWidth = metadata?.CanvasWidth ?? (int)sourceWidth;
        var canvasHeight = metadata?.CanvasHeight ?? (int)sourceHeight;
        var background = metadata?.BackgroundLuminance ?? (byte)0;
        var frames = new byte[frameCount][];
        // WIC returns each GIF frame cropped to its own rectangle and uncomposited, so
        // every frame is drawn at its own offset on a persistent canvas and the canvas
        // is what gets uploaded. Stretching a frame on its own would blow a partial
        // frame up to the full screen and lose both position and occlusion.
        var canvas = kind == RazerOledImageKind.Animation
            ? new byte[RazerOledImageProtocol.PixelCount]
            : null;
        for (var index = 0; index < frameCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // BitmapFrame is not IClosable in the WinRT projection; the decoder owns it.
            var frame = await decoder.GetFrameAsync((uint)index);
            if (kind == RazerOledImageKind.Animation)
            {
                var rectangle = metadata is not null && index < metadata.Frames.Count
                    ? metadata.Frames[index]
                    : new GifFrameRectangle(
                        0, 0, (int)frame.PixelWidth, (int)frame.PixelHeight, 0, 0);
                frames[index] = await CompositeGifFrameAsync(
                    canvas!,
                    frame,
                    rectangle,
                    canvasWidth,
                    canvasHeight,
                    background,
                    cancellationToken).ConfigureAwait(true);
            }
            else
            {
                frames[index] = await ReadScaledLuminanceAsync(
                    frame, cancellationToken).ConfigureAwait(true);
            }
        }

        byte[] raw;
        int? interval;
        if (kind == RazerOledImageKind.Animation)
        {
            raw = RazerOledImageProtocol.BuildRawAnimationData(frames);
            var parsedDelay = metadata is { Frames.Count: > 0 } animation
                ? (int)Math.Round(
                    animation.Frames.Average(item => item.DelayHundredths) * 10d)
                : (int?)null;
            interval = parsedDelay ?? (frameCount == 1 ? 33 : 100);
            interval = Math.Clamp(
                interval.Value,
                RazerOledImageProtocol.MinFrameIntervalMs,
                RazerOledImageProtocol.MaxFrameIntervalMs);
        }
        else
        {
            raw = RazerOledImageProtocol.BuildRawImageData(frames[0]);
            interval = null;
        }

        return new DecodedOledImage(
            raw,
            frameCount,
            interval,
            $"{sourceWidth}×{sourceHeight} → {RazerOledImageProtocol.Width}×{RazerOledImageProtocol.Height}");
    }

    private static byte[] ConvertBgraToLuminance(byte[] bgra)
    {
        var pixels = RazerOledImageProtocol.PixelCount;
        if (bgra.Length != pixels * 4)
            throw new InvalidDataException(
                $"WIC returned {bgra.Length} bytes; expected {pixels * 4} BGRA bytes.");
        var luminance = new byte[pixels];
        for (var index = 0; index < pixels; index++)
        {
            var offset = index * 4;
            luminance[index] = ToLuminance(
                bgra[offset + 2], bgra[offset + 1], bgra[offset]);
        }
        return luminance;
    }

    private static async Task<byte[]> ReadScaledLuminanceAsync(
        BitmapFrame frame,
        CancellationToken cancellationToken)
    {
        var bgra = await ReadScaledBgraAsync(
            frame,
            RazerOledImageProtocol.Width,
            RazerOledImageProtocol.Height,
            BitmapAlphaMode.Premultiplied,
            cancellationToken).ConfigureAwait(true);
        return ConvertBgraToLuminance(bgra);
    }

    private static async Task<byte[]> ReadScaledBgraAsync(
        BitmapFrame frame,
        int width,
        int height,
        BitmapAlphaMode alphaMode,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transform = new BitmapTransform
        {
            ScaledWidth = checked((uint)Math.Max(1, width)),
            ScaledHeight = checked((uint)Math.Max(1, height)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await frame.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            alphaMode,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        return pixels.DetachPixelData();
    }

    /// <summary>
    /// Draws one GIF frame onto the persistent canvas at its own rectangle and returns
    /// what the device shows while this frame is displayed. Pixels written with the
    /// transparent colour index keep the canvas content underneath, matching the
    /// original patch builder, which writes alpha 0 for that index. Disposal is applied
    /// to the canvas afterwards: method 2 restores this frame's area to the background
    /// colour, method 3 restores the content that was there before the frame was drawn,
    /// and methods 0 and 1 keep the frame.
    /// </summary>
    private static async Task<byte[]> CompositeGifFrameAsync(
        byte[] canvas,
        BitmapFrame frame,
        GifFrameRectangle rectangle,
        int canvasWidth,
        int canvasHeight,
        byte background,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = MapToCanvas(
            rectangle,
            canvasWidth,
            canvasHeight,
            RazerOledImageProtocol.Width,
            RazerOledImageProtocol.Height);
        if (destination.Width <= 0 || destination.Height <= 0)
        {
            return (byte[])canvas.Clone();
        }

        var bgra = await ReadScaledBgraAsync(
            frame,
            destination.Width,
            destination.Height,
            BitmapAlphaMode.Straight,
            cancellationToken).ConfigureAwait(true);
        return CompositeFrame(
            canvas, bgra, destination, rectangle.DisposalMethod, background);
    }

    /// <summary>
    /// Draws one already-scaled BGRA frame into its destination rectangle on the
    /// canvas and returns the frame the device shows while it is displayed. Fully
    /// transparent pixels keep the canvas content underneath, which is what the
    /// original patch builder produces by writing alpha 0 for the transparent colour
    /// index. Disposal is applied to the canvas afterwards: method 2 restores this
    /// frame's area to the background colour, method 3 restores the content that was
    /// there before the frame was drawn, and methods 0 and 1 keep the frame.
    /// </summary>
    internal static byte[] CompositeFrame(
        byte[] canvas,
        ReadOnlySpan<byte> bgra,
        CanvasRectangle destination,
        int disposalMethod,
        byte background)
    {
        var width = RazerOledImageProtocol.Width;
        var height = RazerOledImageProtocol.Height;
        if (canvas.Length != RazerOledImageProtocol.PixelCount)
        {
            throw new InvalidDataException("GIF compositor received an unexpected canvas size.");
        }
        if (bgra.Length != destination.Width * destination.Height * 4)
        {
            throw new InvalidDataException(
                $"GIF frame data has {bgra.Length} bytes for a " +
                $"{destination.Width}x{destination.Height} rectangle.");
        }

        var previous = disposalMethod == RestoreToPrevious
            ? (byte[])canvas.Clone()
            : null;
        for (var y = 0; y < destination.Height; y++)
        {
            var targetY = destination.Top + y;
            if (targetY < 0 || targetY >= height) continue;
            for (var x = 0; x < destination.Width; x++)
            {
                var targetX = destination.Left + x;
                if (targetX < 0 || targetX >= width) continue;
                var offset = (y * destination.Width + x) * 4;
                var alpha = bgra[offset + 3];
                if (alpha == 0) continue;
                var targetIndex = targetY * width + targetX;
                var luminance = ToLuminance(
                    bgra[offset + 2], bgra[offset + 1], bgra[offset]);
                // Scaled edges carry partial alpha; blend them instead of cutting a
                // dark fringe into the canvas.
                canvas[targetIndex] = alpha == 255
                    ? luminance
                    : (byte)Math.Clamp(
                        (int)Math.Round(
                            canvas[targetIndex] * (255 - alpha) / 255d +
                            luminance * alpha / 255d),
                        0,
                        255);
            }
        }

        var output = (byte[])canvas.Clone();
        if (disposalMethod == RestoreToBackground)
        {
            Fill(canvas, destination, background);
        }
        else if (previous is not null)
        {
            Restore(canvas, previous, destination);
        }

        return output;
    }

    internal static CanvasRectangle MapToCanvas(
        GifFrameRectangle rectangle, int canvasWidth, int canvasHeight, int width, int height)
    {
        var scaleX = (double)width / Math.Max(1, canvasWidth);
        var scaleY = (double)height / Math.Max(1, canvasHeight);
        var left = (int)Math.Round(rectangle.Left * scaleX, MidpointRounding.AwayFromZero);
        var top = (int)Math.Round(rectangle.Top * scaleY, MidpointRounding.AwayFromZero);
        var destinationWidth = Math.Max(
            1, (int)Math.Round(rectangle.Width * scaleX, MidpointRounding.AwayFromZero));
        var destinationHeight = Math.Max(
            1, (int)Math.Round(rectangle.Height * scaleY, MidpointRounding.AwayFromZero));
        var right = Math.Min(width, left + destinationWidth);
        var bottom = Math.Min(height, top + destinationHeight);
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        return new CanvasRectangle(left, top, right - left, bottom - top);
    }

    private static void Fill(byte[] canvas, CanvasRectangle area, byte value)
    {
        var width = RazerOledImageProtocol.Width;
        for (var y = area.Top; y < area.Top + area.Height; y++)
        {
            Array.Fill(canvas, value, y * width + area.Left, area.Width);
        }
    }

    private static void Restore(byte[] canvas, byte[] previous, CanvasRectangle area)
    {
        var width = RazerOledImageProtocol.Width;
        for (var y = area.Top; y < area.Top + area.Height; y++)
        {
            Array.Copy(
                previous,
                y * width + area.Left,
                canvas,
                y * width + area.Left,
                area.Width);
        }
    }

    private static byte ToLuminance(byte red, byte green, byte blue) =>
        (byte)Math.Clamp(
            (int)Math.Floor(0.299 * red + 0.587 * green + 0.114 * blue), 0, 255);

    internal readonly record struct CanvasRectangle(int Left, int Top, int Width, int Height);

    /// <summary>
    /// Parses the logical screen descriptor and every frame's graphic control extension
    /// straight from the file. WIC exposes neither disposal methods nor frame offsets,
    /// and both decide what a composited frame looks like.
    /// </summary>
    internal static async Task<GifAnimationMetadata?> TryReadGifMetadataAsync(
        StorageFile file,
        CancellationToken cancellationToken)
    {
        if (!file.Name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            return null;
        cancellationToken.ThrowIfCancellationRequested();
        var buffer = await FileIO.ReadBufferAsync(file);
        var bytes = new byte[checked((int)buffer.Length)];
        using (var reader = DataReader.FromBuffer(buffer))
            reader.ReadBytes(bytes);
        return TryParseGifMetadata(bytes);
    }

    /// <summary>
    /// Parses the logical screen descriptor and every frame's graphic control extension
    /// from raw GIF bytes. Image data is skipped without decoding, so this only needs
    /// the block structure.
    /// </summary>
    internal static GifAnimationMetadata? TryParseGifMetadata(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 13 ||
            !(bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F'))
        {
            return null;
        }

        var canvasWidth = bytes[6] | (bytes[7] << 8);
        var canvasHeight = bytes[8] | (bytes[9] << 8);
        if (canvasWidth <= 0 || canvasHeight <= 0)
            return null;

        var packed = bytes[10];
        var hasGlobalTable = (packed & 0x80) != 0;
        var globalTableSize = hasGlobalTable ? 3 * (1 << ((packed & 0x07) + 1)) : 0;
        var backgroundIndex = bytes[11];
        var background = (byte)0;
        if (hasGlobalTable)
        {
            var entry = 13 + backgroundIndex * 3;
            if (entry + 2 < bytes.Length)
            {
                background = ToLuminance(bytes[entry], bytes[entry + 1], bytes[entry + 2]);
            }
        }

        var offset = 13 + globalTableSize;
        var frames = new List<GifFrameRectangle>();
        var pendingDisposal = 0;
        var pendingDelay = DefaultDelayHundredths;
        while (offset < bytes.Length)
        {
            var marker = bytes[offset++];
            if (marker == 0x3B) break;
            if (marker == 0x21)
            {
                if (offset >= bytes.Length) break;
                var label = bytes[offset++];
                if (label == 0xF9 && offset + 5 <= bytes.Length && bytes[offset] == 4)
                {
                    pendingDisposal = (bytes[offset + 1] >> 2) & 0x07;
                    var delay = bytes[offset + 2] | (bytes[offset + 3] << 8);
                    pendingDelay = delay > 0 ? delay : DefaultDelayHundredths;
                }
                offset = SkipGifSubBlocks(bytes, offset);
                continue;
            }
            if (marker == 0x2C)
            {
                if (offset + 9 > bytes.Length) break;
                var left = bytes[offset] | (bytes[offset + 1] << 8);
                var top = bytes[offset + 2] | (bytes[offset + 3] << 8);
                var frameWidth = bytes[offset + 4] | (bytes[offset + 5] << 8);
                var frameHeight = bytes[offset + 6] | (bytes[offset + 7] << 8);
                var localPacked = bytes[offset + 8];
                offset += 9;
                if ((localPacked & 0x80) != 0)
                {
                    offset += 3 * (1 << ((localPacked & 0x07) + 1));
                }
                if (offset < bytes.Length)
                    offset++; // LZW minimum code size.
                offset = SkipGifSubBlocks(bytes, offset);
                if (frameWidth > 0 && frameHeight > 0)
                {
                    frames.Add(new GifFrameRectangle(
                        left, top, frameWidth, frameHeight, pendingDisposal, pendingDelay));
                }
                pendingDisposal = 0;
                pendingDelay = DefaultDelayHundredths;
                continue;
            }
            break;
        }

        if (frames.Count == 0) return null;
        return new GifAnimationMetadata(canvasWidth, canvasHeight, background, frames);
    }

    private static int SkipGifSubBlocks(ReadOnlySpan<byte> bytes, int offset)
    {
        while (offset < bytes.Length)
        {
            var length = bytes[offset++];
            if (length == 0) return offset;
            offset += length;
        }
        return bytes.Length;
    }
}
