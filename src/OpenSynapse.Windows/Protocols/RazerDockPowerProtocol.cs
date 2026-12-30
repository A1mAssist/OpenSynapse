using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerDockPowerState(
    bool HasChargeLimiter,
    bool ChargeLimiterEnabled,
    int ChargeLimit,
    bool HasAutoSleep,
    bool AutoSleepEnabled,
    string? Error);

/// <summary>
/// Mouse Dock Pro (00A4) battery optimizer. The dock's charge limiter and auto-sleep
/// use the shared class 0x07 battery commands: charge limiter 0x92/0x12 and auto-sleep
/// 0x88/0x08. The dock's own 0x93/0x13 pair is Smart Illumination, not the limiter.
/// </summary>
internal static class RazerDockPowerProtocol
{
    private static readonly PackJson Layout = RazerAccessoryWire.Data["powerDock"].Object("product", "profile");
    internal static readonly ushort ProductId = Layout["product"].HexId();
    internal static readonly byte Profile = Layout["profile"].Byte();
    internal static readonly HidFeatureCommand GetChargeLimiter = RazerHidMouseProtocol.Misc["get_battery_charge_limiter"],
        SetChargeLimiter = RazerHidMouseProtocol.Misc["set_battery_charge_limiter"],
        GetAutoSleep = RazerHidMouseProtocol.Misc["get_auto_sleep"], SetAutoSleep = RazerHidMouseProtocol.Misc["set_auto_sleep"];

    internal static bool TryReadChargeLimiter(
        byte[] response,
        out bool enabled,
        out int value)
    {
        enabled = false;
        value = 0;
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < Wire.Single.Length)
        {
            return false;
        }

        (value, enabled) = Wire.ReadCharge(data);
        return true;
    }

    internal static bool TryReadAutoSleep(byte[] response, out bool enabled)
    {
        enabled = false;
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < Wire.Pair.Length)
        {
            return false;
        }

        enabled = data[Wire.Pair[1]] != 0;
        return true;
    }
}
