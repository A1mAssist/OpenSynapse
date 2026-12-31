namespace OpenSynapse.Windows.Devices;

// The working copy (slot 1) refers to a preset by GUID, not by slot number.
internal sealed class OnboardPresetMap
{
    private static readonly Guid AllOnes = new("ffffffff-ffff-ffff-ffff-ffffffffffff");
    internal static readonly Guid FactoryMarker = new("Last-Use Synapse"u8);
    private readonly Dictionary<byte, Guid> _profiles = [];

    internal static bool IsUsable(Guid id) => id != Guid.Empty && id != AllOnes && id != FactoryMarker;
    internal int Count => _profiles.Count;
    internal byte[] MatchingSlots(Guid pointer) => _profiles.Where(p => p.Value == pointer).Select(p => p.Key).ToArray();

    internal Guid RequireUnique(byte slot)
    {
        if (!_profiles.TryGetValue(slot, out var id))
            throw new InvalidOperationException($"Onboard profile {slot} has no usable profile identity.");
        if (_profiles.Any(p => p.Key != slot && p.Value == id))
            throw new InvalidOperationException($"Onboard profile {slot} shares its identity with another onboard profile.");
        return id;
    }

    internal static async Task<OnboardPresetMap> ReadAsync(IReadOnlyList<byte> ids, byte? requiredSlot,
        Func<byte, Task<Guid>> readGuid)
    {
        if (requiredSlot is { } slot && !ids.Contains(slot))
            throw new InvalidOperationException($"Onboard profile {slot} is not present on this device.");
        var map = new OnboardPresetMap();
        foreach (var id in ids.Where(id => id >= 2).Distinct().Order())
        {
            var guid = await readGuid(id).ConfigureAwait(false);
            if (IsUsable(guid)) map._profiles.Add(id, guid);
        }
        return map;
    }
}
