using System.Text.Json;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Command names and byte layouts verified against the official rzDeviceIoT bundles.
/// Callers must treat returned byte payloads as immutable.
/// </summary>
public static class RazerIotProtocol
{
    public const string GetChromaRegionIds = "GetChromaRegionIDs";
    public const string GetChromaEffectIds = "GetChromaEffectIDs";
    public const string GetChromaBrightness = "GetChromaBrightness";
    public const string SetChromaBrightness = "SetChromaBrightness";
    public const string GetChromaEffect = "GetChromaEffect";
    public const string SetChromaEffect = "SetChromaEffect";
    public const string SetChromaFrame = "SetChromaFrame";
    public const string SetChromaFrameV2 = "SetChromaFrameV2";
    public const string GetFirmwareVersion = "GetFirmwareVersion";
    public const string GetSerialNumber = "GetSerialNumber";

    public const int MaxChromaEffectColorBytes = 6;
    private const int MaxUdpDatagramBytes = 65507;

    public static string SerializePayload(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return "[]";
        }

        // System.Text.Json encodes byte[] as Base64. IoTNative expects the
        // middleware's JSON.stringify(byteArray), i.e. a numeric JSON array.
        return JsonSerializer.Serialize(payload.ToArray().Select(value => (int)value).ToArray());
    }

    public static byte[] BuildRegionInfoRequest() => [0, 0];

    public static RazerIotRegionInfo ParseRegionInfo(ReadOnlySpan<byte> data)
    {
        RequireLength(data, 3, "GetChromaRegionIDs");
        return new RazerIotRegionInfo(data[0], data[1], data[2]);
    }

    public static byte[] BuildEffectIdsRequest() => [0, 0];

    public static RazerIotEffectIdInfo ParseEffectIds(ReadOnlySpan<byte> data)
    {
        RequireLength(data, 1, "GetChromaEffectIDs");
        var effectIds = data[1..].ToArray();
        return new RazerIotEffectIdInfo(data[0], effectIds);
    }

    public static byte[] BuildGetBrightnessRequest(byte profileId, byte regionId) => [profileId, regionId];

    public static byte[] BuildSetBrightnessRequest(byte profileId, byte regionId, int percent)
    {
        ValidatePercent(percent, nameof(percent));
        return [profileId, regionId, checked((byte)PercentToRaw(percent))];
    }

    public static RazerIotBrightnessState ParseBrightnessResponse(
        ushort productId,
        byte expectedProfileId,
        byte expectedRegionId,
        ReadOnlySpan<byte> data)
    {
        EnsureSupportedProduct(productId);
        RequireLength(data, 3, "GetChromaBrightness/SetChromaBrightness");
        if (data[0] != expectedProfileId || data[1] != expectedRegionId)
        {
            throw new RazerIotException(
                $"Brightness reply was for profile/region {data[0]}/{data[1]}, expected {expectedProfileId}/{expectedRegionId}.",
                RazerIotFailureKind.MalformedResponse);
        }

        return new RazerIotBrightnessState(data[0], data[1], data[2], RawToPercent(data[2]));
    }

    public static byte[] BuildGetEffectRequest() => [0, 0];

    public static byte[] BuildEffectPayload(RazerIotEffectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var colors = request.Colors ?? [];
        if (colors.Count > MaxChromaEffectColorBytes)
        {
            throw new RazerIotException(
                $"SetChromaEffect carries at most {MaxChromaEffectColorBytes} color bytes; use SetChromaFrameV2 for larger frames.",
                RazerIotFailureKind.InvalidArgument);
        }

        if (colors.Count % 3 != 0)
        {
            throw new RazerIotException(
                "Effect colors must contain complete RGB triplets.",
                RazerIotFailureKind.InvalidArgument);
        }

        var payload = new byte[12];
        payload[0] = request.ProfileId;
        payload[1] = request.RegionId;
        payload[2] = request.EffectId;
        payload[3] = request.Flags;
        payload[4] = request.Rate;
        payload[5] = checked((byte)(colors.Count / 3));
        for (var index = 0; index < colors.Count; index++)
        {
            payload[6 + index] = colors[index];
        }

        return payload;
    }

    public static RazerIotEffectState ParseEffectResponse(
        ushort productId,
        ReadOnlySpan<byte> data,
        byte? expectedProfileId = null,
        byte? expectedRegionId = null)
    {
        EnsureSupportedProduct(productId);
        RequireLength(data, 6, "GetChromaEffect");
        if ((expectedProfileId is { } profile && data[0] != profile) ||
            (expectedRegionId is { } region && data[1] != region))
        {
            throw new RazerIotException(
                $"Effect reply was for profile/region {data[0]}/{data[1]}, expected {expectedProfileId}/{expectedRegionId}.",
                RazerIotFailureKind.MalformedResponse);
        }

        var colorCount = data[5];
        var expectedLength = 6 + colorCount * 3;
        if (data.Length < expectedLength)
        {
            throw new RazerIotException(
                $"Effect reply declares {colorCount} colors but only contains {data.Length} bytes.",
                RazerIotFailureKind.MalformedResponse);
        }

        return new RazerIotEffectState(
            data[0],
            data[1],
            data[2],
            data[3],
            data[4],
            data.Slice(6, colorCount * 3).ToArray());
    }

    public static byte[] BuildLegacyFramePayload(RazerIotProduct product, RazerIotFrame frame)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(frame);
        if (!product.UsesLegacyFrameCommand)
        {
            throw new RazerIotException(
                $"SetChromaFrame is only verified for {RazerIotProduct.KeyLightChroma.Name}.",
                RazerIotFailureKind.InvalidArgument);
        }

        ValidateSingleRow(frame);
        var colors = frame.Colors ?? [];
        var expectedColorBytes = checked((frame.ColumnEnd - frame.ColumnStart + 1) * 3);
        if (colors.Count != expectedColorBytes)
        {
            throw new RazerIotException(
                $"Frame has {colors.Count} color bytes; columns {frame.ColumnStart}..{frame.ColumnEnd} require {expectedColorBytes}.",
                RazerIotFailureKind.InvalidArgument);
        }

        // The middleware only appends the white channel brightness when it is non-zero.
        var appendWhite = frame.WhiteLedBrightness is > 0;
        var payload = new byte[5 + colors.Count + (appendWhite ? 1 : 0)];
        payload[0] = 0;
        payload[1] = frame.RegionId;
        payload[2] = checked((byte)frame.RowStart);
        payload[3] = checked((byte)frame.ColumnStart);
        payload[4] = checked((byte)frame.ColumnEnd);
        for (var index = 0; index < colors.Count; index++)
        {
            payload[5 + index] = colors[index];
        }

        if (appendWhite)
        {
            payload[^1] = frame.WhiteLedBrightness!.Value;
        }

        return payload;
    }

    public static byte[] BuildFrameV2Payload(RazerIotProduct product, RazerIotFrame frame)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(frame);
        if (product.UsesLegacyFrameCommand)
        {
            throw new RazerIotException(
                $"{product.Name} must use the legacy single-row frame command.",
                RazerIotFailureKind.InvalidArgument);
        }

        ValidateRect(frame);
        var colors = frame.Colors ?? [];
        var rows = frame.RowEnd - frame.RowStart + 1;
        var columns = frame.ColumnEnd - frame.ColumnStart + 1;
        var expectedColorBytes = checked(rows * columns * 3);
        if (colors.Count != expectedColorBytes)
        {
            throw new RazerIotException(
                $"Frame has {colors.Count} color bytes; {rows}x{columns} cells require {expectedColorBytes}.",
                RazerIotFailureKind.InvalidArgument);
        }

        var payload = new byte[6 + colors.Count];
        if (payload.Length > MaxUdpDatagramBytes)
        {
            throw new RazerIotException(
                $"SetChromaFrameV2 payload is {payload.Length} bytes, above the UDP limit {MaxUdpDatagramBytes}.",
                RazerIotFailureKind.InvalidArgument);
        }

        payload[0] = frame.RegionId;
        payload[1] = RazerIotCatalog.FrameV2Type;
        payload[2] = checked((byte)frame.RowStart);
        payload[3] = checked((byte)frame.RowEnd);
        payload[4] = checked((byte)frame.ColumnStart);
        payload[5] = checked((byte)frame.ColumnEnd);
        for (var index = 0; index < colors.Count; index++)
        {
            payload[6 + index] = colors[index];
        }

        return payload;
    }

    public static int PercentToRaw(int percent)
    {
        ValidatePercent(percent, nameof(percent));
        return checked((int)JsRound(percent * 255d / 100d));
    }

    public static int RawToPercent(byte raw) => checked((int)JsRound(raw * 100d / 255d));

    public static string ParseFirmwareVersion(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            throw new RazerIotException("Firmware version reply was empty.", RazerIotFailureKind.MalformedResponse);
        }

        return string.Join('.', data.ToArray());
    }

    public static string ParseSerialNumber(ReadOnlySpan<byte> data) =>
        new(data.ToArray().Where(value => value is >= 32 and < 127).Select(value => (char)value).ToArray());

    public static int JsRound(double value) => (int)Math.Floor(value + 0.5d);

    private static void ValidatePercent(int percent, string parameterName)
    {
        if (percent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(parameterName, percent, "Brightness must be between 0 and 100.");
        }
    }

    private static void ValidateSingleRow(RazerIotFrame frame)
    {
        if (frame.RowStart < 0 || frame.RowStart > byte.MaxValue ||
            frame.RowEnd != frame.RowStart ||
            frame.ColumnStart < 0 || frame.ColumnStart > byte.MaxValue ||
            frame.ColumnEnd < frame.ColumnStart || frame.ColumnEnd > byte.MaxValue)
        {
            throw new RazerIotException(
                "SetChromaFrame requires one non-negative row and a valid column range.",
                RazerIotFailureKind.InvalidArgument);
        }
    }

    private static void ValidateRect(RazerIotFrame frame)
    {
        if (frame.RowStart < 0 || frame.RowStart > byte.MaxValue ||
            frame.RowEnd < frame.RowStart || frame.RowEnd > byte.MaxValue ||
            frame.ColumnStart < 0 || frame.ColumnStart > byte.MaxValue ||
            frame.ColumnEnd < frame.ColumnStart || frame.ColumnEnd > byte.MaxValue)
        {
            throw new RazerIotException(
                "SetChromaFrameV2 requires non-negative, inclusive row and column ranges.",
                RazerIotFailureKind.InvalidArgument);
        }
    }

    private static void EnsureSupportedProduct(ushort productId)
    {
        if (!RazerIotCatalog.TryGet(productId, out _))
        {
            throw new RazerIotException(
                $"Product 0x{productId:X4} is not in the verified IoT catalog.",
                RazerIotFailureKind.InvalidArgument);
        }
    }

    private static void RequireLength(ReadOnlySpan<byte> data, int minimumLength, string command)
    {
        if (data.Length < minimumLength)
        {
            throw new RazerIotException(
                $"{command} reply was {data.Length} bytes; at least {minimumLength} were required.",
                RazerIotFailureKind.MalformedResponse);
        }
    }
}
