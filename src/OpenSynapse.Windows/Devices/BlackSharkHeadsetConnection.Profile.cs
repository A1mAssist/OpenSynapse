using OpenSynapse.Core.Profiles;
using static OpenSynapse.Windows.Protocols.BlackSharkV3ProProtocol;

namespace OpenSynapse.Windows.Devices;

public sealed partial record BlackSharkHeadsetConnection
{
    internal string? PhysicalDeviceKey { get; init; }
    internal bool SingleProfileCandidate { get; init; } = true;

    internal static ushort ProfileProductId(ushort pid) => pid switch
    {
        WirelessProductId => WiredProductId, DongleProductId => UsbProductId, _ => pid,
    };

    private string ProfileKeyPrefix => $"blackshark:1532:{ProfileProductId(ProductId):X4}:";

    internal string GetProfileDeviceKey(string? serial)
    {
        if (!string.IsNullOrWhiteSpace(serial)) return serial.Trim();
        if (!SupportsSpeakerEq(ProductId)) return $"1532:{ProductId:X4}";
        var physical = PhysicalDeviceKey ?? WindowsHidDiscovery.GetPhysicalDeviceKey(DevicePath,
            Guid.TryParse(ContainerId, out var id) ? id : null);
        return ProfileKeyPrefix + physical;
    }

    internal async Task<bool> MigrateLegacyProfileAsync(ProfileDocument document, string key,
        Func<CancellationToken, Task<bool>> save, CancellationToken token, bool saveWhenUnchanged = false)
    {
        var legacy = FindLegacyKey(document, key);
        if (legacy is null) return !saveWhenUnchanged || await save(token);
        var moved = document.Profiles.Where(pair => pair.Value.Devices.ContainsKey(legacy) && !pair.Value.Devices.ContainsKey(key))
            .Select(pair => pair.Key).ToArray();
        if (moved.Length == 0) return !saveWhenUnchanged || await save(token);
        foreach (var name in moved) Move(name, legacy, key);
        var saved = false;
        try { return saved = await save(token); }
        finally
        {
            if (!saved) foreach (var name in moved) Move(name, key, legacy);
        }

        void Move(string profileName, string from, string to)
        {
            // Saving can normalize and replace a profile's Devices dictionary.
            if (!document.Profiles.TryGetValue(profileName, out var profile) || profile.Devices.ContainsKey(to) ||
                !profile.Devices.Remove(from, out var settings)) return;
            profile.Devices.Add(to, settings);
            if (StringComparer.OrdinalIgnoreCase.Equals(document.ActiveProfileName, profileName) &&
                !ReferenceEquals(document.Devices, profile.Devices))
            {
                document.Devices.Remove(from);
                document.Devices.TryAdd(to, settings);
            }
        }
    }

    private string? FindLegacyKey(ProfileDocument document, string key)
    {
        if (!SupportsSpeakerEq(ProductId)) return null;
        var comparer = StringComparer.OrdinalIgnoreCase;
        var keys = document.Profiles.Values.SelectMany(profile => profile.Devices.Keys).ToHashSet(comparer);
        var physical = GetProfileDeviceKey(null);
        // A newly readable serial can claim its own physical entry even with another headset connected.
        if (!comparer.Equals(key, physical) && keys.Contains(physical)) return physical;

        if (!SingleProfileCandidate) return null;
        var canonical = ProfileProductId(ProductId);
        var wired = $"1532:{canonical:X4}";
        var dongle = $"1532:{(canonical == WiredProductId ? WirelessProductId : DongleProductId):X4}";
        if (keys.Contains(wired) == keys.Contains(dongle) || keys.Any(other =>
            other.StartsWith(ProfileKeyPrefix, StringComparison.OrdinalIgnoreCase) && !comparer.Equals(other, key))) return null;
        var legacy = keys.Contains(wired) ? wired : dongle;
        // Two independently saved entries in one profile are not evidence they belong to the same headset.
        return document.Profiles.Values.Any(p => p.Devices.ContainsKey(legacy) && p.Devices.ContainsKey(key)) ? null : legacy;
    }
}
