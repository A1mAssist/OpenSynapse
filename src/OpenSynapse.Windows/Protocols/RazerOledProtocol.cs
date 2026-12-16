using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerOledScreensaverOption(byte Mode, byte Item);

public readonly record struct RazerChromaBrightnessStatus(byte ProfileId, byte RegionId, byte Status);

public readonly record struct RazerOledImageIdentity(
    byte ImageType,
    byte ImageIndex,
    byte[] Guid);

public readonly record struct RazerOledImageChecksum(
    byte ImageType,
    byte ImageIndex,
    bool Valid,
    uint Checksum);

public readonly record struct RazerOledAnimationFps(byte Index, byte Fps);

public readonly record struct RazerCommandDialActiveMode(
    byte ProfileId,
    byte ModeId,
    byte DisplayOrder,
    byte TotalEnabledFunctions);

public sealed record RazerCommandDialModeState(
    byte ProfileId,
    IReadOnlyList<byte> Flags);

/// <summary>
/// Protocol 25 class 0x17 OLED commands from the 028D, 02A6 and 02B3 keyboard
/// middleware bundles. Each tuple below is [dataSize, 0x17, commandId]; the
/// argument builders reproduce the bytes the middleware writes before sendCommand.
/// </summary>
public static class RazerOledProtocol
{
    public const byte CommandClass = 0x17;
    public const int AnimationStateCount = 6;
    public const int ImageStateCount = 10;
    public const byte ImageTypeAnimation = 2;
    public const byte ImageTypeImage = 9;
    public const byte GetImageGuidCommandId = 0x8F;
    public const byte GetImageChecksumCommandId = 0x90;
    public const byte GetAnimationFpsCommandId = 0x91;

    private const byte GetBrightnessCommandId = 0x83;
    private const byte SetBrightnessCommandId = 0x03;
    private const byte GetTimeToHomeCommandId = 0x84;
    private const byte SetTimeToHomeCommandId = 0x04;
    private const byte GetLanguageCommandId = 0x85;
    private const byte SetLanguageCommandId = 0x05;
    private const byte GetTimeToDimCommandId = 0x86;
    private const byte SetHomeScreenActiveItemCommandId = 0x0D;
    private const byte GetHomeScreenActiveItemCommandId = 0x8D;
    private const byte GetScreensaverOptionCommandId = 0x96;
    private const byte SetScreensaverOptionCommandId = 0x16;
    private const byte SetHomeScreenImageStateCommandId = 0x15;
    private const byte GetHomeScreenImageStateCommandId = 0x95;
    private const byte GetHomeScreenAnimationStateCommandId = 0x94;
    private const byte SetHomeScreenAnimationStateCommandId = 0x14;
    private const byte GetHomeScreenParameterCommandId = 0x82;
    private const byte SetHomeScreenParameterCommandId = 0x02;
    private const byte SetSystemInformationCommandId = 0x09;
    private const byte SetAudioMeterCommandId = 0x0A;
    private const byte SetTimeToDimCommandId = 0x06;
    private const byte GetLowBatteryWarningPercentageCommandId = 0x92;
    private const byte SetLowBatteryWarningPercentageCommandId = 0x12;
    private const byte SetUpdateVolumeCommandId = 0x0B;
    private const byte GetChromaBrightnessStatusCommandId = 0x98;
    private const byte SetChromaBrightnessStatusCommandId = 0x18;
    private const byte GetCommandDialActiveModeCommandId = 0x80;
    private const byte SetCommandDialActiveModeCommandId = 0x00;
    private const byte GetCommandDialModeStateCommandId = 0x81;
    private const byte SetCommandDialModeStateCommandId = 0x01;

    public static byte[] CreateGetBrightnessRequest(byte transactionId) =>
        Create(transactionId, 1, GetBrightnessCommandId);

    // The middleware caps the brightness percentage at 100 before writing the byte.
    public static byte[] CreateSetBrightnessRequest(byte transactionId, byte brightness) =>
        Create(
            transactionId,
            1,
            SetBrightnessCommandId,
            brightness >= 100 ? (byte)100 : brightness);

    public static byte[] CreateGetTimeToHomeRequest(byte transactionId) =>
        Create(transactionId, 1, GetTimeToHomeCommandId);

    public static byte[] CreateSetTimeToHomeRequest(byte transactionId, byte choice)
    {
        if (choice > 4)
            throw new ArgumentOutOfRangeException(nameof(choice), "OLED time to home accepts 0 through 4.");
        return Create(transactionId, 1, SetTimeToHomeCommandId, choice);
    }

    public static byte[] CreateGetLanguageRequest(byte transactionId) =>
        Create(transactionId, 1, GetLanguageCommandId);

    public static byte[] CreateSetLanguageRequest(byte transactionId, byte language) =>
        Create(transactionId, 1, SetLanguageCommandId, language);

    // The middleware copies the selected item into both payload bytes.
    public static byte[] CreateSetHomeScreenActiveItemRequest(byte transactionId, byte activeItem) =>
        Create(transactionId, 2, SetHomeScreenActiveItemCommandId, activeItem, activeItem);

    public static byte[] CreateGetScreensaverOptionRequest(byte transactionId) =>
        Create(transactionId, 2, GetScreensaverOptionCommandId);

    public static byte[] CreateSetScreensaverOptionRequest(
        byte transactionId,
        byte mode,
        byte item) =>
        Create(transactionId, 2, SetScreensaverOptionCommandId, mode, item);

    public static byte[] CreateSetHomeScreenImageStateRequest(
        byte transactionId,
        ReadOnlySpan<byte> imageStates)
    {
        if (imageStates.Length != ImageStateCount)
        {
            throw new ArgumentException(
                $"OLED home screen image state requires {ImageStateCount} bytes.",
                nameof(imageStates));
        }

        return RazerFeatureReport.CreateRequest(
            transactionId,
            ImageStateCount,
            CommandClass,
            SetHomeScreenImageStateCommandId,
            imageStates);
    }

    public static byte[] CreateGetHomeScreenAnimationStateRequest(byte transactionId) =>
        Create(transactionId, AnimationStateCount, GetHomeScreenAnimationStateCommandId);

    public static byte[] CreateSetHomeScreenAnimationStateRequest(
        byte transactionId,
        ReadOnlySpan<byte> animationStates)
    {
        if (animationStates.Length != AnimationStateCount)
            throw new ArgumentException(
                $"OLED home screen animation state requires {AnimationStateCount} bytes.",
                nameof(animationStates));
        return Create(transactionId, AnimationStateCount, SetHomeScreenAnimationStateCommandId,
            animationStates.ToArray());
    }

    public static byte[] CreateGetHomeScreenImageStateRequest(byte transactionId) =>
        Create(transactionId, ImageStateCount, GetHomeScreenImageStateCommandId);

    public static byte[] CreateGetHomeScreenActiveItemRequest(byte transactionId) =>
        Create(transactionId, 2, GetHomeScreenActiveItemCommandId);

    public static byte[] CreateSetTimeToDimRequest(byte transactionId, byte minutes) =>
        Create(transactionId, 1, SetTimeToDimCommandId, minutes);

    public static byte[] CreateGetTimeToDimRequest(byte transactionId) =>
        Create(transactionId, 1, GetTimeToDimCommandId);

    public static byte[] CreateGetLowBatteryWarningPercentageRequest(byte transactionId) =>
        Create(transactionId, 1, GetLowBatteryWarningPercentageCommandId);

    public static byte[] CreateSetLowBatteryWarningPercentageRequest(
        byte transactionId,
        byte percentage) =>
        Create(transactionId, 1, SetLowBatteryWarningPercentageCommandId, percentage);

    public static byte[] CreateGetHomeScreenParameterRequest(
        byte transactionId,
        byte homeScreenType)
    {
        if (homeScreenType > 7)
            throw new ArgumentOutOfRangeException(nameof(homeScreenType));
        // rzDevice25 selects [7, 0x17, 0x82] for ordinary home-screen types and
        // [19, 0x17, 0x82] for system information. Both carry the requested type in
        // data byte zero. Reading without that type asks the keyboard for an
        // undocumented payload.
        var size = homeScreenType == RazerOledProfileCodec.SystemInfo ? 19 : 7;
        return Create(
            transactionId,
            checked((byte)size),
            GetHomeScreenParameterCommandId,
            homeScreenType);
    }

    public static byte[] CreateSetHomeScreenParameterRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < 1 or > 19 || payload[0] > 7)
            throw new ArgumentOutOfRangeException(nameof(payload));
        // The keyboard's middleware always sends a seven-byte layout buffer, or a
        // nineteen-byte buffer for system information, with unused fields zeroed.
        var size = payload[0] == RazerOledProfileCodec.SystemInfo ? 19 : 7;
        if (payload.Length > size)
            throw new ArgumentOutOfRangeException(nameof(payload));
        var padded = new byte[size];
        payload.CopyTo(padded);
        return Create(transactionId, checked((byte)size), SetHomeScreenParameterCommandId, padded);
    }

    public static byte[] CreateSetSystemInformationRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 40)
            throw new ArgumentException("OLED system information requires 40 bytes.", nameof(payload));
        return Create(transactionId, 40, SetSystemInformationCommandId, payload.ToArray());
    }

    public static byte[] CreateSetAudioMeterRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 33)
            throw new ArgumentException("OLED audio meter requires 33 bytes.", nameof(payload));
        return Create(transactionId, 33, SetAudioMeterCommandId, payload.ToArray());
    }

    public static byte[] CreateGetImageGuidRequest(
        byte transactionId,
        byte imageType,
        byte imageIndex) =>
        Create(transactionId, 22, GetImageGuidCommandId, imageType, imageIndex);

    public static byte[] CreateGetImageChecksumRequest(
        byte transactionId,
        byte imageType,
        byte imageIndex) =>
        Create(transactionId, 7, GetImageChecksumCommandId, imageType, imageIndex);

    public static byte[] CreateGetAnimationFpsRequest(byte transactionId, byte index) =>
        Create(transactionId, 2, GetAnimationFpsCommandId, index);

    // The caller passes [volume, isMuted ? 1 : 0] to the middleware.
    public static byte[] CreateSetUpdateVolumeRequest(
        byte transactionId,
        byte volume,
        bool muted) =>
        Create(transactionId, 2, SetUpdateVolumeCommandId, volume, muted ? (byte)1 : (byte)0);

    public static byte[] CreateGetChromaBrightnessStatusRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, 3, GetChromaBrightnessStatusCommandId, profileId);

    public static byte[] CreateSetChromaBrightnessStatusRequest(
        byte transactionId,
        byte profileId,
        byte regionId,
        byte status) =>
        Create(
            transactionId,
            3,
            SetChromaBrightnessStatusCommandId,
            profileId,
            regionId,
            status);

    public static byte[] CreateGetCommandDialActiveModeRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, 4, GetCommandDialActiveModeCommandId, profileId);

    public static byte[] CreateSetCommandDialActiveModeRequest(
        byte transactionId,
        byte profileId,
        byte modeId,
        byte displayOrder,
        byte totalEnabledFunctions) =>
        Create(
            transactionId,
            4,
            SetCommandDialActiveModeCommandId,
            profileId,
            modeId,
            displayOrder,
            totalEnabledFunctions);

    public static byte[] CreateGetCommandDialModeStateRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, 11, GetCommandDialModeStateCommandId, profileId);

    public static byte[] CreateSetCommandDialModeStateRequest(
        byte transactionId,
        byte profileId,
        ReadOnlySpan<byte> flags)
    {
        if (flags.Length != RazerKnobProtocol.ModeStateFlagCount)
        {
            throw new ArgumentException(
                $"Command dial state requires {RazerKnobProtocol.ModeStateFlagCount} flags.",
                nameof(flags));
        }

        return Create(
            transactionId,
            11,
            SetCommandDialModeStateCommandId,
            [profileId, .. flags]);
    }

    public static byte ReadBrightness(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    public static byte ReadTimeToHome(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    public static byte ReadLanguage(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    // The active item is in the second response byte, not the first.
    public static byte ReadHomeScreenActiveItem(ReadOnlySpan<byte> response) =>
        Data(response, 2)[1];

    public static RazerOledScreensaverOption ReadScreensaverOption(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 2);
        return new RazerOledScreensaverOption(data[0], data[1]);
    }

    public static byte[] ReadHomeScreenAnimationState(ReadOnlySpan<byte> response) =>
        Data(response, AnimationStateCount).ToArray();

    public static byte[] ReadHomeScreenImageState(ReadOnlySpan<byte> response) =>
        Data(response, ImageStateCount).ToArray();

    public static byte ReadTimeToDim(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    public static byte ReadLowBatteryWarningPercentage(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    public static byte ReadUpdateVolume(ReadOnlySpan<byte> response) =>
        Data(response, 1)[0];

    public static RazerOledImageIdentity ReadImageIdentity(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 22);
        if (data[0] is not (ImageTypeAnimation or ImageTypeImage) ||
            (data[0] == ImageTypeAnimation && data[1] > 7) ||
            (data[0] == ImageTypeImage && data[1] > 9))
        {
            throw new InvalidDataException(
                $"OLED image identity has invalid type/index 0x{data[0]:X2}/{data[1]}.");
        }

        return new RazerOledImageIdentity(data[0], data[1], data[2..22].ToArray());
    }

    public static RazerOledImageChecksum ReadImageChecksum(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 7);
        if (data[0] is not (ImageTypeAnimation or ImageTypeImage) ||
            (data[0] == ImageTypeAnimation && data[1] > 7) ||
            (data[0] == ImageTypeImage && data[1] > 9))
        {
            throw new InvalidDataException(
                $"OLED image checksum has invalid type/index 0x{data[0]:X2}/{data[1]}.");
        }

        return new RazerOledImageChecksum(
            data[0],
            data[1],
            data[2] != 0,
            ((uint)data[3] << 24) |
            ((uint)data[4] << 16) |
            ((uint)data[5] << 8) |
            data[6]);
    }

    public static RazerOledAnimationFps ReadAnimationFps(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 2);
        if (data[0] > 7)
            throw new InvalidDataException($"OLED animation FPS index {data[0]} is out of range.");
        return new RazerOledAnimationFps(data[0], data[1]);
    }

    public static RazerChromaBrightnessStatus ReadChromaBrightnessStatus(
        ReadOnlySpan<byte> response)
    {
        var data = Data(response, 3);
        return new RazerChromaBrightnessStatus(data[0], data[1], data[2]);
    }

    public static RazerCommandDialActiveMode ReadCommandDialActiveMode(
        ReadOnlySpan<byte> response)
    {
        var data = Data(response, 4);
        return new RazerCommandDialActiveMode(data[0], data[1], data[2], data[3]);
    }

    public static RazerCommandDialModeState ReadCommandDialModeState(
        ReadOnlySpan<byte> response)
    {
        var data = Data(response, 11);
        return new RazerCommandDialModeState(data[0], data[1..].ToArray());
    }

    private static byte[] Create(
        byte transactionId,
        byte dataSize,
        byte commandId,
        params byte[] arguments) =>
        RazerFeatureReport.CreateRequest(
            transactionId,
            dataSize,
            CommandClass,
            commandId,
            arguments);

    private static ReadOnlySpan<byte> Data(ReadOnlySpan<byte> response, int length)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidDataException(
                $"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        }

        if (response[RazerFeatureReport.DataSizeOffset] < length)
        {
            throw new InvalidDataException(
                $"Razer OLED response declares {response[RazerFeatureReport.DataSizeOffset]} data bytes; {length} required.");
        }

        return response.Slice(RazerFeatureReport.ArgumentsOffset, length);
    }
}
