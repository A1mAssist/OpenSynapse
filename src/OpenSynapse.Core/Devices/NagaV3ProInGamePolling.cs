using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Core.Devices;

/// <summary>
/// Razer Naga V3 Pro exposes separate wired and wireless polling rates for the
/// in-game override. The official 00E7 bundle defaults both to 1000 Hz and
/// selects the wireless value only when the active transport is the 00E8
/// receiver (the same dongle check used by taskMakerSetPollingRateByGMS).
/// </summary>
public static class NagaV3ProInGamePolling
{
    public const int DefaultRateHertz = 1_000;

    public static bool Supports(ushort productId) => productId is 0x00E7 or 0x00E8;

    public static bool IsWireless(ushort productId) => productId == 0x00E8;

    public static int? ResolveRate(MouseProfileSettings? settings, ushort productId)
    {
        if (settings is null || !Supports(productId) || settings.InGamePollingRateEnabled != true)
        {
            return null;
        }

        return (IsWireless(productId)
            ? settings.InGamePollingRateWirelessHertz
            : settings.InGamePollingRateWiredHertz) ?? DefaultRateHertz;
    }
}
