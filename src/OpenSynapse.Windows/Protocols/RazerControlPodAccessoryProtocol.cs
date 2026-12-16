namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerControlPodState(
    int? Brightness,
    int? RollerDirection,
    int? LowBatteryPercent,
    int? Language,
    int? TimeToHomeMinutes,
    int? TimeToDimMinutes,
    int? HomeScreenActiveItem,
    RazerControlPodScreensaver? Screensaver,
    string? Error);

internal readonly record struct RazerControlPodScreensaver(byte Mode, byte Item);

/// <summary>
/// Shared class 0x17 helpers present in the 0566/0567 bundles. The 0566 Wireless
/// Control Pod declares no OLED component, so OpenSynapse does not expose this as
/// a display surface for that accessory.
/// </summary>
internal static class RazerControlPodAccessoryProtocol
{
    internal const byte CommandClass = 0x17;
    internal const byte GetBrightness = 0x83;
    internal const byte SetBrightness = 0x03;
    internal const byte GetRollerDirection = 0x8C;
    internal const byte SetRollerDirection = 0x0C;
    internal const byte GetLanguage = 0x85;
    internal const byte SetLanguage = 0x05;
    internal const byte GetTimeToHome = 0x84;
    internal const byte SetTimeToHome = 0x04;
    internal const byte GetTimeToDim = 0x86;
    internal const byte SetTimeToDim = 0x06;
    internal const byte GetHomeScreenActiveItem = 0x8D;
    internal const byte SetHomeScreenActiveItem = 0x0D;
    internal const byte GetScreensaver = 0x96;
    internal const byte SetScreensaver = 0x16;
    internal const byte GetLowBattery = 0x92;
    internal const byte SetLowBattery = 0x12;

    internal static int ReadByte(byte[] response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        return data.Length == 0
            ? throw new InvalidDataException("Control Pod response has no data byte.")
            : data[0];
    }

    internal static (byte Mode, byte Item) ReadPair(byte[] response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        return data.Length < 2
            ? throw new InvalidDataException("Control Pod response has fewer than two data bytes.")
            : (data[0], data[1]);
    }
}
