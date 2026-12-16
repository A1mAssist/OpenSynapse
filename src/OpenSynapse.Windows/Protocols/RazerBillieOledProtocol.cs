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
    internal const byte ReportId = 0x02;
    internal const byte TransactionId = 0x60;
    internal const byte CommandClass = 0x17;
    internal const int ReportLength = 64;

    // AudioBillieT1Wired constants: Get/Set pairs are not symmetric.
    internal const byte GetBrightness = 0x83;
    internal const byte SetBrightness = 0x03;
    internal const byte GetTimeToHome = 0x84;
    internal const byte SetTimeToHome = 0x04;
    internal const byte GetLanguage = 0x85;
    internal const byte SetLanguage = 0x05;
    internal const byte GetTimeToDim = 0x86;
    internal const byte SetTimeToDim = 0x06;
    internal const byte GetHomeScreenActiveItem = 0x8D;
    internal const byte SetHomeScreenActiveItem = 0x0D;
    internal const byte GetScreensaver = 0x96;
    internal const byte SetScreensaver = 0x16;
    internal const byte GetHomeScreenParameter = 0x82;
    internal const byte SetHomeScreenParameter = 0x02;
    internal const byte UpdateSystemInformation = 0x09;
    internal const byte SetHomeScreenAnimationState = 0x14;
    internal const byte GetHomeScreenAnimationState = 0x94;
    internal const byte SetHomeScreenImageState = 0x15;
    internal const byte GetHomeScreenImageState = 0x95;
    internal const byte GetCommandDialActiveMode = 0x80;
    internal const byte SetCommandDialActiveMode = 0x00;
    internal const byte GetCommandDialModeState = 0x81;
    internal const byte SetCommandDialModeState = 0x01;
    internal const byte GetImageGuid = 0x8F;
    internal const byte GetImageChecksum = 0x90;
    internal const byte GetAnimationFps = 0x91;
    internal const int AnimationSlotCount = 6;
    internal const int ImageSlotCount = 10;
    internal const int SystemInformationLength = 40;
    internal const int DialModeStateCount = 9;
    internal const byte HomeScreenTypeOff = 7;

    internal static byte[] CreateGet(byte command) => Create(command, []);

    internal static byte[] CreateSet(byte command, ReadOnlySpan<byte> payload) =>
        Create(command, payload);

    internal static byte[] CreateSetHomeScreenActiveItem(byte item) =>
        CreateSet(SetHomeScreenActiveItem, [item]);

    internal static byte[] CreateSetHomeScreenParameter(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < 1 or > 19)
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
        out byte[] data)
    {
        status = 0;
        data = [];
        if (report.Length < ReportLength ||
            report[0] != ReportId ||
            report[2] != TransactionId ||
            report[7] != CommandClass ||
            report[8] != expectedCommand)
        {
            return false;
        }

        var declaredLength = report[6];
        if (declaredLength > ReportLength - 9)
            return false;
        status = report[1];
        data = report.Slice(9, declaredLength).ToArray();
        return true;
    }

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

    internal static RazerOledImageIdentity ReadImageIdentity(ReadOnlySpan<byte> data)
    {
        var identity = ReadExact(data, 22);
        if (identity[0] is not (RazerOledProtocol.ImageTypeAnimation or RazerOledProtocol.ImageTypeImage) ||
            (identity[0] == RazerOledProtocol.ImageTypeAnimation && identity[1] > 7) ||
            (identity[0] == RazerOledProtocol.ImageTypeImage && identity[1] > 9))
        {
            throw new InvalidDataException(
                $"Billie OLED image identity has invalid type/index 0x{identity[0]:X2}/{identity[1]}.");
        }
        return new RazerOledImageIdentity(identity[0], identity[1], identity[2..].ToArray());
    }

    internal static RazerOledImageChecksum ReadImageChecksum(ReadOnlySpan<byte> data)
    {
        var checksum = ReadExact(data, 7);
        if (checksum[0] is not (RazerOledProtocol.ImageTypeAnimation or RazerOledProtocol.ImageTypeImage) ||
            (checksum[0] == RazerOledProtocol.ImageTypeAnimation && checksum[1] > 7) ||
            (checksum[0] == RazerOledProtocol.ImageTypeImage && checksum[1] > 9))
        {
            throw new InvalidDataException(
                $"Billie OLED image checksum has invalid type/index 0x{checksum[0]:X2}/{checksum[1]}.");
        }
        return new RazerOledImageChecksum(
            checksum[0],
            checksum[1],
            checksum[2] != 0,
            ((uint)checksum[3] << 24) |
            ((uint)checksum[4] << 16) |
            ((uint)checksum[5] << 8) |
            checksum[6]);
    }

    internal static RazerOledAnimationFps ReadAnimationFps(ReadOnlySpan<byte> data)
    {
        var fps = ReadExact(data, 2);
        if (fps[0] > 7)
            throw new InvalidDataException($"Billie OLED animation FPS index {fps[0]} is out of range.");
        return new RazerOledAnimationFps(fps[0], fps[1]);
    }

    private static byte[] Create(byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ReportLength - 10)
        {
            throw new ArgumentException("OLED payload exceeds the 64-byte report.");
        }

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = TransactionId;
        report[6] = (byte)payload.Length;
        report[7] = CommandClass;
        report[8] = command;
        payload.CopyTo(report.AsSpan(9));
        return report;
    }
}
