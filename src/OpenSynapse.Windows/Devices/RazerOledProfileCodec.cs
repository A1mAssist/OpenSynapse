using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Converts verified class 0x17 OLED home-screen settings into the wire payloads used by
/// BlackWidow V4 Pro 75% (02B3) and Kraken V4 Pro (0567/0568). No unspecified byte is
/// defaulted when a complete layout is required: callers receive an explicit error rather
/// than silently replacing a user's hardware layout.
/// </summary>
internal static class RazerOledProfileCodec
{
    internal const byte Animation = 0;
    internal const byte Image = 1;
    internal const byte BannerText = 2;
    internal const byte DeviceInfo = 3;
    internal const byte Emote = 4;
    internal const byte AudioDisplay = 5;
    internal const byte SystemInfo = 6;
    internal const byte Off = 7;

    internal const int ImageSlotCount = 10;
    internal const int AnimationSlotCount = 6;
    internal const int BannerImageSlotCount = 8;
    internal const int SystemInfoItemCount = 6;
    internal const int SystemInfoPositionCount = 12;

    internal static int ExpectedHomeScreenParameterLength(byte type) => type switch
    {
        Animation or Image => 2,
        BannerText => 5,
        DeviceInfo or Emote or Off => 1,
        AudioDisplay => 5,
        SystemInfo => 19,
        _ => throw new ArgumentOutOfRangeException(
            nameof(type), type, $"Unknown OLED home screen type 0x{type:X2}."),
    };

    internal static byte EncodeAnimationSlot(int slotIndex)
    {
        if (slotIndex is < 0 or >= AnimationSlotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        return checked((byte)(slotIndex + 1));
    }

    internal static int DecodeAnimationSlot(byte raw)
    {
        if (raw is < 1 or > AnimationSlotCount)
            throw new InvalidDataException(
                $"OLED animation slot 0x{raw:X2} is outside the documented 1..6 range.");
        return raw - 1;
    }

    internal static byte EncodeImageSlot(int slotIndex) => slotIndex switch
    {
        >= 0 and <= 8 => checked((byte)(slotIndex + 1)),
        9 => 0x10,
        _ => throw new ArgumentOutOfRangeException(nameof(slotIndex)),
    };

    internal static int DecodeImageSlot(byte raw) => raw switch
    {
        >= 1 and <= 9 => raw - 1,
        0x10 => 9,
        _ => throw new InvalidDataException(
            $"OLED image slot 0x{raw:X2} is not IMAGE_1..IMAGE_9 or IMAGE_10 (0x10)."),
    };

    internal static byte[] BuildHomeScreenParameter(OledProfileSettings settings, bool billie = false)
    {
        var configuredType = settings.HomeScreenType
            ?? throw new InvalidDataException("OLED home screen type is not set.");
        if (configuredType is < Animation or > Off)
            throw new ArgumentOutOfRangeException(
                nameof(settings.HomeScreenType), configuredType, "OLED home screen type must be 0..7.");
        var type = (byte)configuredType;
        return type switch
        {
            Animation => [Animation, EncodeAnimationSlot(Required(settings.HomeScreenSlot, nameof(settings.HomeScreenSlot)))],
            Image => [Image, EncodeImageSlot(Required(settings.HomeScreenSlot, nameof(settings.HomeScreenSlot)))],
            BannerText =>
            [
                BannerText,
                RequiredFlag(settings.BannerImageState, nameof(settings.BannerImageState)),
                RequiredByte(settings.BannerPosition, nameof(settings.BannerPosition), 1),
                RequiredByte(settings.BannerScrollDirection, nameof(settings.BannerScrollDirection), 3),
                RequiredByte(settings.BannerImageIndex, nameof(settings.BannerImageIndex), 7),
            ],
            DeviceInfo or Emote or Off => [type],
            AudioDisplay =>
            [
                AudioDisplay,
                RequiredFlag(settings.VisualizerState, nameof(settings.VisualizerState)),
                RequiredByte(settings.VisualizerType, nameof(settings.VisualizerType), 2),
                RequiredFlag(settings.MediaInformationState, nameof(settings.MediaInformationState)),
                RequiredByte(settings.AudioPosition, nameof(settings.AudioPosition), 1),
            ],
            SystemInfo => BuildSystemInfoLayout(settings, billie),
            _ => throw new ArgumentOutOfRangeException(nameof(settings.HomeScreenType)),
        };
    }

    internal static OledProfileSettings DecodeHomeScreenParameter(
        ReadOnlySpan<byte> payload,
        bool billie = false)
    {
        if (payload.Length == 0)
            throw new InvalidDataException("OLED home screen parameter payload is empty.");
        var type = payload[0];
        var expected = ExpectedHomeScreenParameterLength(type);
        if (payload.Length != expected)
            throw new InvalidDataException(
                $"OLED home screen type {type} requires {expected} bytes; got {payload.Length}.");

        var result = new OledProfileSettings
        {
            HomeScreenType = type,
            HardwareHomeScreenParameter = payload.ToArray(),
        };
        switch (type)
        {
            case Animation:
                result.HomeScreenSlot = DecodeAnimationSlot(payload[1]);
                break;
            case Image:
                result.HomeScreenSlot = DecodeImageSlot(payload[1]);
                break;
            case BannerText:
                result.BannerImageState = CheckedFlag(payload[1], "banner image state");
                result.BannerPosition = CheckedByte(payload[2], 1, "banner position");
                result.BannerScrollDirection =
                    CheckedByte(payload[3], 3, "banner scroll direction");
                result.BannerImageIndex = CheckedByte(payload[4], 7, "banner image index");
                break;
            case AudioDisplay:
                result.VisualizerState = CheckedFlag(payload[1], "visualizer state");
                result.VisualizerType = CheckedByte(payload[2], 2, "visualizer type");
                result.MediaInformationState =
                    CheckedFlag(payload[3], "media information state");
                result.AudioPosition = CheckedByte(payload[4], 1, "audio position");
                break;
            case SystemInfo:
                result.SystemInfoItemTypes =
                [
                    CheckedItem((payload[1] >> 4) & 0xF),
                    CheckedItem(payload[1] & 0xF),
                    CheckedItem((payload[2] >> 4) & 0xF),
                    CheckedItem(payload[2] & 0xF),
                    CheckedItem((payload[3] >> 4) & 0xF),
                    CheckedItem(payload[3] & 0xF),
                ];
                result.SystemInfoSlideSwitchInterval = payload[4];
                if (!billie)
                {
                    if (payload[5] != 0)
                    {
                        throw new InvalidDataException(
                            $"02B3 system information reserved byte is 0x{payload[5]:X2}, expected 0.");
                    }
                    result.SystemInfoTemperatureFormat = 0;
                }
                else
                {
                    result.SystemInfoTemperatureFormat =
                        CheckedByte(payload[5], 1, "temperature format");
                }
                result.SystemInfoNotificationFlags =
                    CheckedByte(payload[6], 15, "notification flags");
                result.SystemInfoItemPositions = new int[SystemInfoPositionCount];
                for (var index = 0; index < SystemInfoPositionCount; index++)
                    result.SystemInfoItemPositions[index] = payload[7 + index];
                break;
        }

        return result;
    }

    internal static void ValidateHomeScreenParameter(
        ReadOnlySpan<byte> payload,
        bool billie = false) =>
        _ = DecodeHomeScreenParameter(payload, billie);

    internal static byte[] BuildSystemInformation(
        PerformanceSnapshot snapshot,
        double? laptopBatteryPercent = null,
        byte temperatureUnit = 0,
        byte timeFormat = 0,
        DateTimeOffset? nowOverride = null)
    {
        if (temperatureUnit > 1)
            throw new ArgumentOutOfRangeException(nameof(temperatureUnit));
        if (timeFormat > 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeFormat), timeFormat,
                "System information time format must be 0 (AM), 1 (PM), or 2 (24-hour).");
        }

        var payload = new byte[40];
        payload[0] = 1;
        payload[1] = Percent(snapshot.CpuUsagePercent);
        payload[5] = 2;
        WriteTemperature(payload, 6, snapshot.CpuTemperatureCelsius, temperatureUnit);
        payload[8] = temperatureUnit;
        payload[10] = 3;
        payload[11] = Percent(snapshot.GpuUsagePercent);
        payload[15] = 4;
        WriteTemperature(payload, 16, snapshot.GpuTemperatureCelsius, temperatureUnit);
        payload[18] = temperatureUnit;
        payload[20] = 5;
        payload[21] = snapshot.MemoryUsedBytes is { } used &&
            snapshot.MemoryTotalBytes is { } total && total > 0
                ? Percent(used * 100d / total)
                : (byte)0;
        payload[25] = 6;
        payload[30] = 7;
        var now = nowOverride ?? DateTimeOffset.Now;
        var use24Hour = timeFormat == 2;
        var hour = use24Hour
            ? now.Hour
            : now.Hour % 12 == 0 ? 12 : now.Hour % 12;
        payload[31] = checked((byte)hour);
        payload[32] = checked((byte)now.Minute);
        payload[33] = checked((byte)now.Second);
        payload[34] = use24Hour ? (byte)2 : now.Hour >= 12 ? (byte)1 : (byte)0;
        payload[35] = 8;
        payload[36] = Percent(laptopBatteryPercent);
        return payload;
    }

    internal static void ValidateSystemInformationPayload(
        ReadOnlySpan<byte> payload,
        string parameterName = "payload")
    {
        if (payload.Length != 40)
            throw new ArgumentException("OLED system information requires 40 bytes.", parameterName);
        ReadOnlySpan<byte> markers = [1, 2, 3, 4, 5, 6, 7, 8];
        ReadOnlySpan<int> positions = [0, 5, 10, 15, 20, 25, 30, 35];
        for (var index = 0; index < positions.Length; index++)
        {
            if (payload[positions[index]] != markers[index])
            {
                throw new InvalidDataException(
                    $"OLED system information marker at byte {positions[index]} is invalid.");
            }
        }

        foreach (var offset in new[] { 1, 11, 21, 36 })
        {
            if (payload[offset] > 100)
            {
                throw new InvalidDataException(
                    $"OLED system information percentage at byte {offset} exceeds 100.");
            }
        }
        if (payload[8] > 1 || payload[18] > 1 || payload[34] > 2)
        {
            throw new InvalidDataException(
                "OLED system information unit or time format flag is invalid.");
        }
        var hour = payload[31];
        if ((payload[34] == 2 && hour > 23) || (payload[34] != 2 && hour is < 1 or > 12))
            throw new InvalidDataException("OLED system information hour is out of range.");
        if (payload[32] > 59 || payload[33] > 59)
            throw new InvalidDataException("OLED system information time is out of range.");
    }

    internal static void ValidateSystemInformationReadback(
        ReadOnlySpan<byte> readback,
        ReadOnlySpan<byte> written)
    {
        if (readback.Length is < 37 or > 40)
            throw new InvalidDataException(
                $"OLED system information readback must be 37 to 40 bytes; got {readback.Length}.");
        var candidate = new byte[40];
        written.CopyTo(candidate);
        readback[..37].CopyTo(candidate);
        ValidateSystemInformationPayload(candidate);
        if (!readback[..26].SequenceEqual(written[..26]) ||
            !readback.Slice(30, 7).SequenceEqual(written.Slice(30, 7)))
        {
            throw new InvalidOperationException(
                "OLED system information readback did not match the published values.");
        }
    }

    private static byte[] BuildSystemInfoLayout(OledProfileSettings settings, bool billie)
    {
        var items = settings.SystemInfoItemTypes;
        var positions = settings.SystemInfoItemPositions;
        if (items is null || items.Length != SystemInfoItemCount)
            throw new InvalidDataException(
                "OLED system information requires six configured item types.");
        if (positions is null || positions.Length != SystemInfoPositionCount)
            throw new InvalidDataException(
                "OLED system information requires twelve configured positions.");
        if (items.Any(value => value is < 0 or > 9))
            throw new InvalidDataException("OLED system information item type is out of range.");
        if (positions.Any(value => value is < 0 or > 255))
            throw new InvalidDataException("OLED system information position is out of range.");

        var interval = RequiredByte(
            settings.SystemInfoSlideSwitchInterval, nameof(settings.SystemInfoSlideSwitchInterval), 255);
        var notifications = RequiredByte(
            settings.SystemInfoNotificationFlags, nameof(settings.SystemInfoNotificationFlags), 15);
        var temperatureFormat = billie
            ? RequiredByte(
                settings.SystemInfoTemperatureFormat,
                nameof(settings.SystemInfoTemperatureFormat), 1)
            : (byte)0;

        var payload = new byte[19];
        payload[0] = SystemInfo;
        payload[1] = PackPair(items[0], items[1]);
        payload[2] = PackPair(items[2], items[3]);
        payload[3] = PackPair(items[4], items[5]);
        payload[4] = interval;
        payload[5] = temperatureFormat;
        payload[6] = notifications;
        for (var index = 0; index < SystemInfoPositionCount; index++)
            payload[7 + index] = checked((byte)positions[index]);
        return payload;
    }

    private static byte PackPair(int left, int right) =>
        checked((byte)(((left & 0xF) << 4) | (right & 0xF)));

    private static byte RequiredFlag(int? value, string name) =>
        RequiredByte(value, name, 1);

    private static byte RequiredByte(int? value, string name, int maximum)
    {
        if (value is not { } actual)
            throw new InvalidDataException($"{name} is required for this OLED layout.");
        if (actual < 0 || actual > maximum)
            throw new ArgumentOutOfRangeException(name, actual, $"{name} must be 0..{maximum}.");
        return checked((byte)actual);
    }

    private static int Required(int? value, string name) =>
        value ?? throw new InvalidDataException($"{name} is required for this OLED layout.");

    private static int CheckedFlag(byte value, string label) =>
        value <= 1 ? value : throw new InvalidDataException($"OLED {label} is not boolean.");

    private static int CheckedByte(byte value, int maximum, string label) =>
        value <= maximum
            ? value
            : throw new InvalidDataException(
                $"OLED {label} 0x{value:X2} exceeds the documented maximum 0x{maximum:X2}.");

    private static int CheckedItem(int value) =>
        value <= 9
            ? value
            : throw new InvalidDataException(
                $"OLED system information item 0x{value:X} is not defined.");

    private static byte Percent(double? value) =>
        value is double finite && double.IsFinite(finite)
            ? (byte)Math.Clamp((int)Math.Round(finite), 0, 100)
            : (byte)0;

    private static void WriteTemperature(
        byte[] payload,
        int offset,
        double? value,
        byte temperatureUnit)
    {
        var normalized = value is double finite && double.IsFinite(finite)
            ? finite * (temperatureUnit == 1 ? 9d / 5d : 1d) +
              (temperatureUnit == 1 ? 32d : 0d)
            : 0d;
        var clamped = Math.Clamp((int)Math.Round(normalized), 0, 250);
        payload[offset] = checked((byte)(clamped >> 8));
        payload[offset + 1] = checked((byte)clamped);
    }
}
