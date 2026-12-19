using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Bundle-declared polling links. Wolverine V3 Pro PC (0A57) and Wolverine V4 Pro
/// (0A74) set syncWiredAndWirelessPollingRate, so both links keep one value.
/// Wolverine V3 Pro (0A4C), V3 Pro PlayStation (1025) and Raiju V3 Pro (1030)
/// keep independent wired and wireless values: the older single value remains
/// the wired slot, and profiles without the wireless slot fall back to it.
/// </summary>
public static class RazerGamepadPollingPolicy
{
    public static bool SyncsWiredAndWireless(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0A57 or 0x0A74;

    public static bool UsesIndependentWireless(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0A4C or 0x1025 or 0x1030;

    public static int? DesiredRate(
        GamepadProfileSettings profile,
        ushort productId,
        RazerGamepadLink link)
    {
        if (SyncsWiredAndWireless(productId))
        {
            return profile.PollingRateHertz ?? profile.PollingRateWirelessHertz;
        }

        if (UsesIndependentWireless(productId) && link == RazerGamepadLink.Wireless)
        {
            return profile.PollingRateWirelessHertz ?? profile.PollingRateHertz;
        }

        return profile.PollingRateHertz;
    }

    public static void StoreRate(
        GamepadProfileSettings profile,
        ushort productId,
        RazerGamepadLink link,
        int hertz)
    {
        if (SyncsWiredAndWireless(productId))
        {
            profile.PollingRateHertz = hertz;
            profile.PollingRateWirelessHertz = hertz;
            return;
        }

        if (UsesIndependentWireless(productId) && link == RazerGamepadLink.Wireless)
        {
            profile.PollingRateWirelessHertz = hertz;
            return;
        }

        profile.PollingRateHertz = hertz;
    }
}
