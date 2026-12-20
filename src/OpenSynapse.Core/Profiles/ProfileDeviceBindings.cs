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
        // Configured devices plus explicit exclusions, so the user can tick an
        // excluded device back on without every connected device polluting each profile.
        return FilterVisible(profile.Devices.Keys.Concat(profile.ExcludedDeviceKeys));
    }

    /// <summary>
    /// Device rows shown on the profile page: saved devices, explicit exclusions,
    /// and every currently connected device so a newly attached device can be
    /// toggled without writing it into the profile just to display the row.
    /// </summary>
    public static IReadOnlyList<string> CandidateDeviceKeys(
        ProfileDefinition profile,
        IEnumerable<string> connectedDeviceKeys)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(connectedDeviceKeys);
        return FilterVisible(profile.Devices.Keys
            .Concat(profile.ExcludedDeviceKeys)
            .Concat(connectedDeviceKeys));
    }

    private static IReadOnlyList<string> FilterVisible(IEnumerable<string> keys)
    {
        var source = keys.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var instanceBases = source
            .Where(IsInstanceKey)
            .Select(key =>
            {
                TryGetBaseKey(key, out var baseKey);
                return baseKey;
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return source
            .Where(key => !IsBareKey(key, out var baseKey) || !instanceBases.Contains(baseKey))
            .ToArray();
    }

    public static bool IsExcluded(ProfileDefinition profile, string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(deviceKey)) return false;
        var key = deviceKey.Trim();
        if (profile.ExcludedDeviceKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            return true;
        if (!TryGetBaseKey(key, out var baseKey)) return false;
        return profile.ExcludedDeviceKeys.Any(excluded =>
            TryGetBaseKey(excluded, out var excludedBase) &&
            StringComparer.OrdinalIgnoreCase.Equals(baseKey, excludedBase) &&
            (!IsInstanceKey(key) || !IsInstanceKey(excluded)));
    }

    public static bool IsExcluded(ProfileDefinition profile, DeviceBindingKey device)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var key = $"{device.VendorId:X4}:{device.ProductId:X4}:" + device.InstanceId.Trim();
        return IsExcluded(profile, key);
    }

    /// <summary>Removes the device and remembers that this profile should not re-add it.</summary>
    public static bool Exclude(ProfileDefinition profile, string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        var key = deviceKey.Trim();
        var removed = Remove(profile, key);
        if (!profile.ExcludedDeviceKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
        {
            profile.ExcludedDeviceKeys.Add(key);
            removed = true;
        }
        return removed;
    }

    /// <summary>Lets the device participate in this profile again.</summary>
    public static bool Include(ProfileDefinition profile, string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        var key = deviceKey.Trim();
        return profile.ExcludedDeviceKeys.RemoveAll(item =>
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(item, key)) return true;
            if (!TryGetBaseKey(key, out var baseKey) ||
                !TryGetBaseKey(item, out var itemBase) ||
                !StringComparer.OrdinalIgnoreCase.Equals(baseKey, itemBase))
            {
                return false;
            }
            return !IsInstanceKey(key) || !IsInstanceKey(item);
        }) > 0;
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
