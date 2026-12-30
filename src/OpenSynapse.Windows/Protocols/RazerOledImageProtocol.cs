using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public enum RazerOledImageKind
{
    HomeImage = 0,
    Animation = 1,
}

public readonly record struct RazerOledRawImageInfo(
    int FrameCount,
    int Width,
    int Height,
    int FrameBytes,
    uint Checksum);

/// <summary>
/// 232x64 4-bit grayscale payload from the BlackWidow 02B3 outputImage pipeline and the
/// Billie 0567/0568 flash upload classes. Pixel nibbles are low-nibble first, rows are
/// top-to-bottom and luma is floor(0.299R + 0.587G + 0.114B).
/// </summary>
public static class RazerOledImageProtocol
{
    public const int Width = 232;
    public const int Height = 64;
    public const int PixelCount = Width * Height;
    public const int FrameBytes = PixelCount / 2;
    public const int RawHeaderLength = 12;
    public const int MaxAnimationFrames = 150;
    public const int MinFrameIntervalMs = 30;
    public const int MaxFrameIntervalMs = 1000;
    public const int GuidLength = 20;
    public const int ImageSlotCount = 10;
    public const int AnimationSlotCount = 6;
    public const int AnimationHardwareSlotOffset = 2;

    private static readonly OpenSynapse.Core.DevicePacks.PackJson Header = RazerOledWire.Image["rawHeader"]
        .Object("framesLE", "widthLE", "heightLE");
    private static readonly int FramesOffset = Header["framesLE"].Integer(0, RawHeaderLength - 4),
        WidthOffset = Header["widthLE"].Integer(0, RawHeaderLength - 4),
        HeightOffset = Header["heightLE"].Integer(0, RawHeaderLength - 4);

    public static byte[] BuildRawImageData(ReadOnlySpan<byte> luminance)
    {
        if (luminance.Length != PixelCount)
        {
            throw new ArgumentException(
                $"OLED frame requires {PixelCount} luminance bytes; got {luminance.Length}.",
                nameof(luminance));
        }

        var raw = new byte[RawHeaderLength + FrameBytes];
        WriteHeader(raw, 1, Width, Height);
        PackFrame(luminance, raw.AsSpan(RawHeaderLength));
        return raw;
    }

    public static byte[] BuildRawAnimationData(IReadOnlyList<byte[]> luminanceFrames)
    {
        ArgumentNullException.ThrowIfNull(luminanceFrames);
        if (luminanceFrames.Count is < 1 or > MaxAnimationFrames)
        {
            throw new ArgumentOutOfRangeException(
                nameof(luminanceFrames),
                luminanceFrames.Count,
                $"OLED animation requires 1 through {MaxAnimationFrames} frames.");
        }

        var raw = new byte[checked(RawHeaderLength + luminanceFrames.Count * FrameBytes)];
        WriteHeader(raw, luminanceFrames.Count, Width, Height);
        for (var frame = 0; frame < luminanceFrames.Count; frame++)
        {
            var pixels = luminanceFrames[frame]
                ?? throw new ArgumentException("OLED animation contains a null frame.", nameof(luminanceFrames));
            if (pixels.Length != PixelCount)
            {
                throw new ArgumentException(
                    $"OLED frame {frame} requires {PixelCount} luminance bytes; got {pixels.Length}.",
                    nameof(luminanceFrames));
            }

            PackFrame(
                pixels,
                raw.AsSpan(RawHeaderLength + frame * FrameBytes, FrameBytes));
        }

        return raw;
    }

    public static byte[] ConvertRgbToLuminance(
        ReadOnlySpan<byte> rgb,
        int width = Width,
        int height = Height)
    {
        var pixels = checked(width * height);
        if (width <= 0 || height <= 0 || rgb.Length != pixels * 3)
        {
            throw new ArgumentException(
                $"RGB frame requires {pixels * 3} bytes for {width}x{height}; got {rgb.Length}.",
                nameof(rgb));
        }

        var result = new byte[pixels];
        for (var index = 0; index < pixels; index++)
        {
            var offset = index * 3;
            var luma = (int)Math.Floor(
                0.299 * rgb[offset] +
                0.587 * rgb[offset + 1] +
                0.114 * rgb[offset + 2]);
            result[index] = (byte)Math.Clamp(luma, 0, 255);
        }

        return result;
    }

    public static void PackFrame(ReadOnlySpan<byte> luminance, Span<byte> destination)
    {
        if (luminance.Length != PixelCount)
        {
            throw new ArgumentException(
                $"OLED frame requires {PixelCount} luminance bytes; got {luminance.Length}.",
                nameof(luminance));
        }

        if (destination.Length != FrameBytes)
        {
            throw new ArgumentException(
                $"Packed OLED frame requires {FrameBytes} bytes; got {destination.Length}.",
                nameof(destination));
        }

        destination.Clear();
        for (var pixel = 0; pixel < PixelCount; pixel++)
        {
            var nibble = (byte)(luminance[pixel] >> 4);
            var index = pixel >> 1;
            if ((pixel & 1) == 0)
                destination[index] |= nibble;
            else
                destination[index] |= (byte)(nibble << 4);
        }
    }

    public static RazerOledRawImageInfo Validate(
        ReadOnlySpan<byte> raw,
        RazerOledImageKind kind)
    {
        if (raw.Length < RawHeaderLength)
        {
            throw new InvalidDataException("OLED image data is shorter than its 12-byte header.");
        }

        var frames = BinaryPrimitives.ReadUInt32LittleEndian(raw[FramesOffset..]);
        var width = BinaryPrimitives.ReadUInt32LittleEndian(raw[WidthOffset..]);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(raw[HeightOffset..]);
        if (width != Width || height != Height)
        {
            throw new InvalidDataException(
                $"OLED image dimensions must be {Width}x{Height}; got {width}x{height}.");
        }

        var maximumFrames = kind == RazerOledImageKind.Animation
            ? MaxAnimationFrames
            : 1;
        if (frames is < 1 || frames > (uint)maximumFrames)
        {
            throw new InvalidDataException(
                $"OLED {kind} frame count must be 1..{maximumFrames}; got {frames}.");
        }

        var expectedLength = checked(
            (long)RawHeaderLength + (long)frames * FrameBytes);
        if (raw.Length != expectedLength)
        {
            throw new InvalidDataException(
                $"OLED {kind} data for {frames} frame(s) must be {expectedLength} bytes; got {raw.Length}.");
        }

        return new RazerOledRawImageInfo(
            (int)frames,
            Width,
            Height,
            FrameBytes,
            ComputeChecksum(raw));
    }

    public static uint ComputeChecksum(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < RawHeaderLength)
            throw new InvalidDataException("OLED image data does not contain a payload.");
        uint sum = 0;
        foreach (var value in raw[RawHeaderLength..])
            sum += value;
        return sum;
    }

    public static void WriteChecksumBigEndian(Span<byte> destination, uint checksum)
    {
        if (destination.Length < 4)
            throw new ArgumentException("A checksum requires four bytes.", nameof(destination));
        BinaryPrimitives.WriteUInt32BigEndian(destination, checksum);
    }

    public static void ValidateGuid(ReadOnlySpan<byte> guid, string parameterName = "guid")
    {
        if (guid.Length != RazerOledWire.GuidLength)
        {
            throw new ArgumentException(
                $"OLED image GUID requires {GuidLength} bytes; got {guid.Length}.",
                parameterName);
        }
    }

    public static byte[] CreateGuid() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(RazerOledWire.GuidLength);

    public static void ValidateSlot(RazerOledImageKind kind, int hardwareSlot)
    {
        if (kind == RazerOledImageKind.Animation)
        {
            if (hardwareSlot < RazerOledWire.AnimationOffset ||
                hardwareSlot >= RazerOledWire.AnimationOffset + RazerOledWire.AnimationSlots)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(hardwareSlot),
                    hardwareSlot,
                    "OLED animation flash slots are 2..7.");
            }
            return;
        }

        if (hardwareSlot < 0 || hardwareSlot >= RazerOledWire.ImageSlots)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hardwareSlot),
                hardwareSlot,
                "OLED home image flash slots are 0..9.");
        }
    }

    public static int ToHardwareSlot(RazerOledImageKind kind, int userSlot)
    {
        if (kind == RazerOledImageKind.Animation)
        {
            if (userSlot < 0 || userSlot >= RazerOledWire.AnimationSlots)
                throw new ArgumentOutOfRangeException(nameof(userSlot), userSlot,
                    "OLED animation slots are 0..5.");
            return userSlot + RazerOledWire.AnimationOffset;
        }

        if (userSlot < 0 || userSlot >= RazerOledWire.ImageSlots)
            throw new ArgumentOutOfRangeException(nameof(userSlot), userSlot,
                "OLED image slots are 0..9.");
        return userSlot;
    }

    public static byte ToImageType(RazerOledImageKind kind) => kind switch
    {
        RazerOledImageKind.HomeImage => RazerOledWire.ImageType,
        RazerOledImageKind.Animation => RazerOledWire.AnimationType,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static void WriteHeader(Span<byte> raw, int frames, int width, int height)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(raw[FramesOffset..], checked((uint)frames));
        BinaryPrimitives.WriteUInt32LittleEndian(raw[WidthOffset..], checked((uint)width));
        BinaryPrimitives.WriteUInt32LittleEndian(raw[HeightOffset..], checked((uint)height));
    }
}
