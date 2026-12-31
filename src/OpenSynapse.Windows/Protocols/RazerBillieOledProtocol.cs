namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Kraken V4 Pro (AudioBillieT1) class 0x17 OLED settings. This is the
/// OLEDSettings branch of the 64-byte report-id-2 sender: the payload length is at
/// byte 6, class 0x17 at byte 7, the command at byte 8 and the payload from byte 9.
/// It is intentionally separate from the 91-byte Control Pod dialect, whose
/// get/set command numbers are reversed for several settings.
/// </summary>
internal static class RazerBillieOledProtocol
{
    // AudioBillieT1Wired constants: Get/Set pairs are not symmetric.
    internal static readonly byte GetBrightness = RazerOledWire.Id(nameof(GetBrightness));
    internal static readonly byte SetBrightness = RazerOledWire.Id(nameof(SetBrightness));
    internal static readonly byte GetTimeToHome = RazerOledWire.Id(nameof(GetTimeToHome));
    internal static readonly byte SetTimeToHome = RazerOledWire.Id(nameof(SetTimeToHome));
    internal static readonly byte GetLanguage = RazerOledWire.Id(nameof(GetLanguage));
    internal static readonly byte SetLanguage = RazerOledWire.Id(nameof(SetLanguage));
    internal static readonly byte GetTimeToDim = RazerOledWire.Id(nameof(GetTimeToDim));
    internal static readonly byte SetTimeToDim = RazerOledWire.Id(nameof(SetTimeToDim));
    internal static readonly byte GetHomeScreenActiveItem = RazerOledWire.Id(nameof(GetHomeScreenActiveItem));
    internal static readonly byte SetHomeScreenActiveItem = RazerOledWire.Id(nameof(SetHomeScreenActiveItem));
    internal static readonly byte GetScreensaver = RazerOledWire.Id(nameof(GetScreensaver));
    internal static readonly byte SetScreensaver = RazerOledWire.Id(nameof(SetScreensaver));
    internal static readonly byte GetHomeScreenParameter = RazerOledWire.Id(nameof(GetHomeScreenParameter));
    internal static readonly byte SetHomeScreenParameter = RazerOledWire.Id(nameof(SetHomeScreenParameter));
    internal static readonly byte UpdateSystemInformation = RazerOledWire.Id(nameof(UpdateSystemInformation));
    internal static readonly byte SetHomeScreenAnimationState = RazerOledWire.Id(nameof(SetHomeScreenAnimationState));
    internal static readonly byte GetHomeScreenAnimationState = RazerOledWire.Id(nameof(GetHomeScreenAnimationState));
    internal static readonly byte SetHomeScreenImageState = RazerOledWire.Id(nameof(SetHomeScreenImageState));
    internal static readonly byte GetHomeScreenImageState = RazerOledWire.Id(nameof(GetHomeScreenImageState));
    internal static readonly byte GetCommandDialActiveMode = RazerOledWire.Id(nameof(GetCommandDialActiveMode));
    internal static readonly byte SetCommandDialActiveMode = RazerOledWire.Id(nameof(SetCommandDialActiveMode));
    internal static readonly byte GetCommandDialModeState = RazerOledWire.Id(nameof(GetCommandDialModeState));
    internal static readonly byte SetCommandDialModeState = RazerOledWire.Id(nameof(SetCommandDialModeState));
    internal static readonly byte GetImageGuid = RazerOledWire.Id(nameof(GetImageGuid));
    internal static readonly byte GetImageChecksum = RazerOledWire.Id(nameof(GetImageChecksum));
    internal static readonly byte GetAnimationFps = RazerOledWire.Id(nameof(GetAnimationFps));
    internal static readonly int AnimationSlotCount = RazerOledWire.AnimationSlots;
    internal static readonly int ImageSlotCount = RazerOledWire.ImageSlots;
    internal static readonly int SystemInformationLength = RazerOledWire.Size(nameof(UpdateSystemInformation));
    internal static readonly int DialModeStateCount = RazerOledWire.Billie.DialStateCount;
    internal const byte HomeScreenTypeOff = 7;

    internal static byte[] CreateGet(byte command) => RazerOledWire.Billie.Create(command, []);

    internal static byte[] CreateSet(byte command, ReadOnlySpan<byte> payload) =>
        RazerOledWire.Billie.Create(command, payload);

    internal static byte[] CreateSetHomeScreenActiveItem(byte item) =>
        CreateSet(SetHomeScreenActiveItem, [item]);

    internal static byte[] CreateSetHomeScreenParameter(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload.Length > RazerOledWire.HomeSize(Devices.RazerOledProfileCodec.SystemInfo))
            throw new ArgumentOutOfRangeException(nameof(payload));
        return CreateSet(SetHomeScreenParameter, payload);
    }

    internal static byte[] CreateUpdateSystemInformation(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != SystemInformationLength)
            throw new ArgumentException(
                $"System information requires {SystemInformationLength} bytes.", nameof(payload));
        return CreateSet(UpdateSystemInformation, payload);
    }

    internal static byte[] CreateSetHomeScreenAnimationState(ReadOnlySpan<byte> states)
    {
        if (states.Length != AnimationSlotCount)
            throw new ArgumentException(
                $"Animation state requires {AnimationSlotCount} bytes.", nameof(states));
        return CreateSet(SetHomeScreenAnimationState, states);
    }

    internal static byte[] CreateSetHomeScreenImageState(ReadOnlySpan<byte> states)
    {
        if (states.Length != ImageSlotCount)
            throw new ArgumentException(
                $"Image state requires {ImageSlotCount} bytes.", nameof(states));
        return CreateSet(SetHomeScreenImageState, states);
    }

    internal static byte[] CreateSetCommandDialActiveMode(byte mode) =>
        CreateSet(SetCommandDialActiveMode, [mode]);

    internal static byte[] CreateSetCommandDialModeState(ReadOnlySpan<byte> states)
    {
        if (states.Length != DialModeStateCount)
            throw new ArgumentException(
                $"Command dial state requires {DialModeStateCount} bytes.", nameof(states));
        return CreateSet(SetCommandDialModeState, states);
    }

    internal static byte[] CreateGetImageGuid(byte imageType, byte imageIndex) =>
        CreateSet(GetImageGuid, [imageType, imageIndex]);

    internal static byte[] CreateGetImageChecksum(byte imageType, byte imageIndex) =>
        CreateSet(GetImageChecksum, [imageType, imageIndex]);

    internal static byte[] CreateGetAnimationFps(byte index) =>
        CreateSet(GetAnimationFps, [index]);

    internal static bool TryRead(
        ReadOnlySpan<byte> report,
        byte expectedCommand,
        out byte status,
        out byte[] data) => RazerOledWire.Billie.TryRead(report, expectedCommand, out status, out data);

    internal static byte ReadByte(ReadOnlySpan<byte> data) =>
        data.Length >= 1
            ? data[0]
            : throw new InvalidDataException("OLED response has no data byte.");

    internal static (byte Mode, byte Item) ReadPair(ReadOnlySpan<byte> data) =>
        data.Length >= 2
            ? (data[0], data[1])
            : throw new InvalidDataException("OLED response has fewer than two data bytes.");

    internal static byte[] ReadExact(ReadOnlySpan<byte> data, int length) =>
        data.Length >= length
            ? data[..length].ToArray()
            : throw new InvalidDataException(
                $"OLED response has fewer than {length} data bytes.");

    internal static RazerOledImageIdentity ReadImageIdentity(ReadOnlySpan<byte> data) => RazerOledWire.ReadIdentity(data);

    internal static RazerOledImageChecksum ReadImageChecksum(ReadOnlySpan<byte> data) => RazerOledWire.ReadChecksum(data);

    internal static RazerOledAnimationFps ReadAnimationFps(ReadOnlySpan<byte> data) => RazerOledWire.ReadFps(data);
}
