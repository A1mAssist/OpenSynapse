using static OpenSynapse.Windows.Protocols.RazerOledWire;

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
/// middleware bundles. The trusted OLED table supplies command IDs, sizes and fields; the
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

    public static byte[] CreateGetBrightnessRequest(byte transactionId) =>
        Create(transactionId, "GetBrightness");

    // The middleware caps the brightness percentage at 100 before writing the byte.
    public static byte[] CreateSetBrightnessRequest(byte transactionId, byte brightness) =>
        Create(transactionId, "SetBrightness",
            brightness >= 100 ? (byte)100 : brightness);

    public static byte[] CreateGetTimeToHomeRequest(byte transactionId) =>
        Create(transactionId, "GetTimeToHome");

    public static byte[] CreateSetTimeToHomeRequest(byte transactionId, byte choice)
    {
        if (choice > 4)
            throw new ArgumentOutOfRangeException(nameof(choice), "OLED time to home accepts 0 through 4.");
        return Create(transactionId, "SetTimeToHome", choice);
    }

    public static byte[] CreateGetLanguageRequest(byte transactionId) =>
        Create(transactionId, "GetLanguage");

    public static byte[] CreateSetLanguageRequest(byte transactionId, byte language) =>
        Create(transactionId, "SetLanguage", language);

    // The middleware copies the selected item into both payload bytes.
    public static byte[] CreateSetHomeScreenActiveItemRequest(byte transactionId, byte activeItem) =>
        Create(transactionId, "SetHomeScreenActiveItem", activeItem);

    public static byte[] CreateGetScreensaverOptionRequest(byte transactionId) =>
        Create(transactionId, "GetScreensaver");

    public static byte[] CreateSetScreensaverOptionRequest(
        byte transactionId,
        byte mode,
        byte item) =>
        Create(transactionId, "SetScreensaver", mode, item);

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

        return Create(transactionId, "SetHomeScreenImageState", imageStates);
    }

    public static byte[] CreateGetHomeScreenAnimationStateRequest(byte transactionId) =>
        Create(transactionId, "GetHomeScreenAnimationState");

    public static byte[] CreateSetHomeScreenAnimationStateRequest(
        byte transactionId,
        ReadOnlySpan<byte> animationStates)
    {
        if (animationStates.Length != AnimationStateCount)
            throw new ArgumentException(
                $"OLED home screen animation state requires {AnimationStateCount} bytes.",
                nameof(animationStates));
        return Create(transactionId, "SetHomeScreenAnimationState",
            animationStates);
    }

    public static byte[] CreateGetHomeScreenImageStateRequest(byte transactionId) =>
        Create(transactionId, "GetHomeScreenImageState");

    public static byte[] CreateGetHomeScreenActiveItemRequest(byte transactionId) =>
        Create(transactionId, "GetHomeScreenActiveItem");

    public static byte[] CreateSetTimeToDimRequest(byte transactionId, byte minutes) =>
        Create(transactionId, "SetTimeToDim", minutes);

    public static byte[] CreateGetTimeToDimRequest(byte transactionId) =>
        Create(transactionId, "GetTimeToDim");

    public static byte[] CreateGetLowBatteryWarningPercentageRequest(byte transactionId) =>
        Create(transactionId, "GetLowBatteryWarningPercentage");

    public static byte[] CreateSetLowBatteryWarningPercentageRequest(
        byte transactionId,
        byte percentage) =>
        Create(transactionId, "SetLowBatteryWarningPercentage", percentage);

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
        return Create(transactionId, "GetHomeScreenParameter", homeScreenType);
    }

    public static byte[] CreateSetHomeScreenParameterRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload[0] > 7)
            throw new ArgumentOutOfRangeException(nameof(payload));
        // The keyboard's middleware always sends a seven-byte layout buffer, or a
        // nineteen-byte buffer for system information, with unused fields zeroed.
        return Create(transactionId, "SetHomeScreenParameter", payload);
    }

    public static byte[] CreateSetSystemInformationRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != RazerOledWire.Size("UpdateSystemInformation"))
            throw new ArgumentException("OLED system information requires 40 bytes.", nameof(payload));
        return Create(transactionId, "UpdateSystemInformation", payload);
    }

    public static byte[] CreateSetAudioMeterRequest(
        byte transactionId,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != RazerOledWire.Size("SetAudioMeter"))
            throw new ArgumentException("OLED audio meter requires 33 bytes.", nameof(payload));
        return Create(transactionId, "SetAudioMeter", payload);
    }

    public static byte[] CreateGetImageGuidRequest(
        byte transactionId,
        byte imageType,
        byte imageIndex) =>
        Create(transactionId, "GetImageGuid", imageType, imageIndex);

    public static byte[] CreateGetImageChecksumRequest(
        byte transactionId,
        byte imageType,
        byte imageIndex) =>
        Create(transactionId, "GetImageChecksum", imageType, imageIndex);

    public static byte[] CreateGetAnimationFpsRequest(byte transactionId, byte index) =>
        Create(transactionId, "GetAnimationFps", index);

    // The caller passes [volume, isMuted ? 1 : 0] to the middleware.
    public static byte[] CreateSetUpdateVolumeRequest(
        byte transactionId,
        byte volume,
        bool muted) =>
        Create(transactionId, "SetUpdateVolume", volume, muted ? (byte)1 : (byte)0);

    public static byte[] CreateGetChromaBrightnessStatusRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, "GetChromaBrightnessStatus", profileId);

    public static byte[] CreateSetChromaBrightnessStatusRequest(
        byte transactionId,
        byte profileId,
        byte regionId,
        byte status) =>
        Create(transactionId, "SetChromaBrightnessStatus",
            profileId,
            regionId,
            status);

    public static byte[] CreateGetCommandDialActiveModeRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, "GetCommandDialActiveMode", profileId);

    public static byte[] CreateSetCommandDialActiveModeRequest(
        byte transactionId,
        byte profileId,
        byte modeId,
        byte displayOrder,
        byte totalEnabledFunctions) =>
        Create(transactionId, "SetCommandDialActiveMode",
            profileId,
            modeId,
            displayOrder,
            totalEnabledFunctions);

    public static byte[] CreateGetCommandDialModeStateRequest(
        byte transactionId,
        byte profileId) =>
        Create(transactionId, "GetCommandDialModeState", profileId);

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

        return Create(transactionId, "SetCommandDialModeState",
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
        Data(response, RazerOledWire.Size("GetHomeScreenActiveItem"))[RazerOledWire.ActiveItem];

    public static RazerOledScreensaverOption ReadScreensaverOption(ReadOnlySpan<byte> response)
    {
        var offsets = RazerOledWire.Screensaver;
        var data = Data(response, offsets.Length);
        return new RazerOledScreensaverOption(data[offsets[0]], data[offsets[1]]);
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

    public static RazerOledImageIdentity ReadImageIdentity(ReadOnlySpan<byte> response) =>
        RazerOledWire.ReadIdentity(Data(response, RazerOledWire.Size("GetImageGuid")));

    public static RazerOledImageChecksum ReadImageChecksum(ReadOnlySpan<byte> response) =>
        RazerOledWire.ReadChecksum(Data(response, RazerOledWire.Size("GetImageChecksum")));

    public static RazerOledAnimationFps ReadAnimationFps(ReadOnlySpan<byte> response) =>
        RazerOledWire.ReadFps(Data(response, RazerOledWire.Size("GetAnimationFps")));

    public static RazerChromaBrightnessStatus ReadChromaBrightnessStatus(ReadOnlySpan<byte> response)
    {
        var offsets = RazerOledWire.Chroma;
        var data = Data(response, offsets.Length);
        return new(data[offsets[0]], data[offsets[1]], data[offsets[2]]);
    }

    public static RazerCommandDialActiveMode ReadCommandDialActiveMode(ReadOnlySpan<byte> response)
    {
        var offsets = RazerOledWire.Dial;
        var data = Data(response, offsets.Length);
        return new(data[offsets[0]], data[offsets[1]], data[offsets[2]], data[offsets[3]]);
    }

    public static RazerCommandDialModeState ReadCommandDialModeState(ReadOnlySpan<byte> response)
    {
        var data = Data(response, RazerOledWire.Size("GetCommandDialModeState"));
        return new(data[RazerOledWire.DialProfile], data[RazerOledWire.DialFlags..].ToArray());
    }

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
