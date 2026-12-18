using System.Globalization;

namespace OpenSynapse.Core.Profiles;

/// <summary>
/// Device-key helpers for the profile page. Pre-instance profiles can leave both
/// <c>VID:PID</c> and <c>VID:PID:InstanceId</c> entries for one product; the bare
/// entry is only a migration fallback once an instance entry exists.
/// </summary>
public static class ProfileDeviceBindings
{
    public static IReadOnlyList<string> VisibleDeviceKeys(ProfileDefinition profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var instanceBases = profile.Devices.Keys
            .Where(IsInstanceKey)
            .Select(key =>
            {
                TryGetBaseKey(key, out var baseKey);
                return baseKey;
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return profile.Devices.Keys
            .Where(key => !IsBareKey(key, out var baseKey) || !instanceBases.Contains(baseKey))
            .ToArray();
    }

    /// <summary>
    /// Removes one device binding from the device layer and every power layer.
    /// A bare legacy alias is removed with its last instance so it cannot reappear
    /// as another device after the user deletes the visible row.
    /// </summary>
    public static bool Remove(ProfileDefinition profile, string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);

        var removed = RemoveExact(profile, deviceKey);
        if (IsInstanceKey(deviceKey) &&
            TryGetBaseKey(deviceKey, out var baseKey) &&
            !profile.Devices.Keys.Any(key =>
                IsInstanceKey(key) &&
                TryGetBaseKey(key, out var existingBase) &&
                StringComparer.OrdinalIgnoreCase.Equals(existingBase, baseKey)))
        {
            removed |= RemoveExact(profile, baseKey);
        }

        return removed;
    }

    private static bool RemoveExact(ProfileDefinition profile, string key)
    {
        var removed = profile.Devices.Remove(key);
        foreach (var power in new[] { profile.PluggedIn, profile.LowPowerAdapter, profile.OnBattery })
        {
            var powerRemoved = power.RazerHidLighting.Remove(key);
            powerRemoved |= power.RazerHidLightingZones.Remove(key);
            powerRemoved |= power.LegacyRazerHidLighting?.Remove(key) == true;
            removed |= powerRemoved;
        }

        return removed;
    }

    private static bool IsBareKey(string key, out string baseKey)
    {
        var parts = key.Split(':', 3);
        if (parts.Length == 2 && TryGetBaseKey(key, out baseKey))
        {
            return true;
        }

        baseKey = key;
        return false;
    }

    private static bool IsInstanceKey(string key)
    {
        var parts = key.Split(':', 3);
        return parts.Length == 3 &&
            !string.IsNullOrWhiteSpace(parts[2]) &&
            TryGetBaseKey(key, out _);
    }

    private static bool TryGetBaseKey(string key, out string baseKey)
    {
        var parts = key.Split(':', 3);
        if (parts.Length >= 2 &&
            ushort.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
            ushort.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            baseKey = $"{parts[0]}:{parts[1]}";
            return true;
        }

        baseKey = key;
        return false;
    }
}
