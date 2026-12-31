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
    internal static readonly byte CommandClass = RazerOledWire.Class;
    internal static readonly byte GetBrightness = RazerOledWire.Id(nameof(GetBrightness));
    internal static readonly byte SetBrightness = RazerOledWire.Id(nameof(SetBrightness));
    internal static readonly byte GetRollerDirection = RazerOledWire.Layla(nameof(GetRollerDirection));
    internal static readonly byte SetRollerDirection = RazerOledWire.Layla(nameof(SetRollerDirection));
    internal static readonly byte GetLanguage = RazerOledWire.Id(nameof(GetLanguage));
    internal static readonly byte SetLanguage = RazerOledWire.Id(nameof(SetLanguage));
    internal static readonly byte GetTimeToHome = RazerOledWire.Id(nameof(GetTimeToHome));
    internal static readonly byte SetTimeToHome = RazerOledWire.Id(nameof(SetTimeToHome));
    internal static readonly byte GetTimeToDim = RazerOledWire.Id(nameof(GetTimeToDim));
    internal static readonly byte SetTimeToDim = RazerOledWire.Id(nameof(SetTimeToDim));
    internal static readonly byte GetHomeScreenActiveItem = RazerOledWire.Id(nameof(GetHomeScreenActiveItem));
    internal static readonly byte SetHomeScreenActiveItem = RazerOledWire.Id(nameof(SetHomeScreenActiveItem));
    internal static readonly byte GetScreensaver = RazerOledWire.Id(nameof(GetScreensaver));
    internal static readonly byte SetScreensaver = RazerOledWire.Id(nameof(SetScreensaver));
    internal static readonly byte GetLowBattery = RazerOledWire.Id("GetLowBatteryWarningPercentage");
    internal static readonly byte SetLowBattery = RazerOledWire.Id("SetLowBatteryWarningPercentage");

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
        return data.Length < RazerOledWire.Size("GetScreensaver")
            ? throw new InvalidDataException("Control Pod response has fewer than two data bytes.")
            : (data[RazerOledWire.Screensaver[0]], data[RazerOledWire.Screensaver[1]]);
    }

    internal static byte ReadHomeItem(byte[] response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < RazerOledWire.Size("GetHomeScreenActiveItem"))
            throw new InvalidDataException("Control Pod home item response is truncated.");
        return data[RazerOledWire.ActiveItem];
    }
}
