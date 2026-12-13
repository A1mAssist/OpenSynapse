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
    internal const ushort ProductId = 0x00A4;
    internal const byte CommandClass = 0x07;
    internal const byte GetChargeLimiter = 0x92;
    internal const byte SetChargeLimiter = 0x12;
    internal const byte GetAutoSleep = 0x88;
    internal const byte SetAutoSleep = 0x08;

    internal static bool TryReadChargeLimiter(
        byte[] response,
        out bool enabled,
        out int value)
    {
        enabled = false;
        value = 0;
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < 1)
        {
            return false;
        }

        // The middleware packs the flag into bit 7: value = data[0] & 0x7F,
        // enabled = (data[0] & 0x80) >> 7.
        enabled = (data[0] & 0x80) != 0;
        value = data[0] & 0x7F;
        return true;
    }

    internal static bool TryReadAutoSleep(byte[] response, out bool enabled)
    {
        enabled = false;
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < 2)
        {
            return false;
        }

        enabled = data[1] != 0;
        return true;
    }
}
