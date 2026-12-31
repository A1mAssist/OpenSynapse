namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// 0566 Wireless Control Pod OLED commands. rzDevice30Layla inherits the rzDevice30
/// class-0x17 table; these are the commands whose payloads are explicit in the bundle.
/// </summary>
public static class RazerLaylaOledProtocol
{
    public static readonly byte CommandClass = RazerOledWire.Class;

    public static readonly byte GetBrightness = RazerOledWire.Layla(nameof(GetBrightness));
    public static readonly byte SetBrightness = RazerOledWire.Layla(nameof(SetBrightness));
    public static readonly byte GetTimeToHome = RazerOledWire.Layla(nameof(GetTimeToHome));
    public static readonly byte SetTimeToHome = RazerOledWire.Layla(nameof(SetTimeToHome));
    public static readonly byte GetTimeToDim = RazerOledWire.Layla(nameof(GetTimeToDim));
    public static readonly byte SetTimeToDim = RazerOledWire.Layla(nameof(SetTimeToDim));
    public static readonly byte GetHomeScreenItem = RazerOledWire.Layla(nameof(GetHomeScreenItem));
    public static readonly byte SetHomeScreenItem = RazerOledWire.Layla(nameof(SetHomeScreenItem));
    public static readonly byte GetLanguage = RazerOledWire.Layla(nameof(GetLanguage));
    public static readonly byte SetLanguage = RazerOledWire.Layla(nameof(SetLanguage));
    public static readonly byte GetLowPowerMode = RazerOledWire.Layla(nameof(GetLowPowerMode));
    public static readonly byte GetRollerDirection = RazerOledWire.Layla(nameof(GetRollerDirection));
    public static readonly byte SetRollerDirection = RazerOledWire.Layla(nameof(SetRollerDirection));
    public static readonly byte GetLowBatteryPercent = RazerOledWire.Layla(nameof(GetLowBatteryPercent));
    public static readonly byte SetLowBatteryPercent = RazerOledWire.Layla(nameof(SetLowBatteryPercent));
    public static readonly byte GetScreensaver = RazerOledWire.Layla(nameof(GetScreensaver));
    public static readonly byte SetScreensaver = RazerOledWire.Layla(nameof(SetScreensaver));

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

        var offsets = RazerOledWire.Screensaver;
        return (data[offsets[0]], data[offsets[1]]);
    }
}
