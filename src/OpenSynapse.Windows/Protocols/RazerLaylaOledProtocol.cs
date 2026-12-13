namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// 0566 Wireless Control Pod OLED commands. rzDevice30Layla inherits the rzDevice30
/// class-0x17 table; these are the commands whose payloads are explicit in the bundle.
/// </summary>
public static class RazerLaylaOledProtocol
{
    public const byte CommandClass = 0x17;

    public const byte GetBrightness = 0x83;
    public const byte SetBrightness = 0x03;
    public const byte GetTimeToHome = 0x84;
    public const byte SetTimeToHome = 0x04;
    public const byte GetTimeToDim = 0x85;
    public const byte SetTimeToDim = 0x05;
    public const byte GetHomeScreenItem = 0x88;
    public const byte SetHomeScreenItem = 0x08;
    public const byte GetLanguage = 0x89;
    public const byte SetLanguage = 0x09;
    public const byte GetLowPowerMode = 0x8A;
    public const byte GetRollerDirection = 0x8C;
    public const byte SetRollerDirection = 0x0C;
    public const byte GetLowBatteryPercent = 0x8D;
    public const byte SetLowBatteryPercent = 0x0D;
    public const byte GetScreensaver = 0x8F;
    public const byte SetScreensaver = 0x0F;

    public const int MaxBrightness = 100;
    public const int MaxLowBatteryPercent = 100;
    public const int MaxTimeToHomeIndex = 4;
    public const int ScreensaverItemCount = 3;

    public static byte[] CreateGet(byte transaction, byte command, byte profileId = 0) =>
        RazerLaylaProtocol.CreateFrame(transaction, CommandClass, command, profileId);

    public static byte[] CreateSet(
        byte transaction,
        byte command,
        ReadOnlySpan<byte> payload,
        byte profileId = 0) =>
        RazerLaylaProtocol.CreateFrame(transaction, CommandClass, command, profileId, payload);

    public static byte ReadByte(RazerBleResponse response, byte expectedCommand)
    {
        if (response.CommandClass != CommandClass ||
            response.CommandId != expectedCommand ||
            response.Payload.Count < 1)
        {
            throw new InvalidDataException(
                $"Layla OLED {expectedCommand:X2} response is malformed.");
        }

        return response.Payload[0];
    }

    public static (byte Mode, byte Item) ReadScreensaver(RazerBleResponse response)
    {
        var data = response.Payload;
        if (response.CommandClass != CommandClass ||
            response.CommandId != GetScreensaver ||
            data.Count < 2)
        {
            throw new InvalidDataException("Layla OLED screensaver response is malformed.");
        }

        return (data[0], data[1]);
    }
}
