using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public static class RazerKeyboardModTap
{
    public const byte JapaneseLayoutId = 12;
    public const byte NormalMenuKeyId = 129;
    public const byte JapaneseMenuKeyId = 59;
    public const byte HoldTime = 250;

    public static bool SupportsStaticHid(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x02B0;

    public static bool IsHidProbeCandidate(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0257 or 0x0269 or 0x0282;

    public static bool SupportsLegacy(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x02D1;

    public static bool UsesJapaneseLayout(ushort productId, byte? layoutId) =>
        RazerProductAliases.Canonical(productId) == 0x0269 ||
        layoutId == JapaneseLayoutId;

    public static IReadOnlyList<byte> GetKeyIds(ushort productId, byte? layoutId)
    {
        var menu = UsesJapaneseLayout(productId, layoutId)
            ? JapaneseMenuKeyId
            : NormalMenuKeyId;
        return [62, 64, menu, 57];
    }

    public static IReadOnlyList<RazerAnalogModTapAssignment> GetDefaultAssignments(
        ushort productId,
        byte? layoutId,
        bool enabled)
    {
        var menu = UsesJapaneseLayout(productId, layoutId)
            ? JapaneseMenuKeyId
            : NormalMenuKeyId;
        return
        [
            new(62, enabled, 80, HoldTime),
            new(64, enabled, 79, HoldTime),
            new(menu, enabled, 81, HoldTime),
            new(57, enabled, 82, HoldTime),
        ];
    }

    public static bool IsEnabled(RazerAnalogKeyModTapTable table) =>
        table.Entries.Any(entry => entry.Enabled);

    public static IReadOnlyList<RazerAnalogModTapAssignment> CreateTargetAssignments(
        RazerAnalogKeyModTapTable current,
        ushort productId,
        byte? layoutId,
        bool enabled)
    {
        var defaults = GetDefaultAssignments(productId, layoutId, enabled)
            .ToDictionary(entry => entry.KeyId);
        var remaining = defaults.Keys.ToHashSet();
        var seen = new HashSet<byte>();
        var result = new List<RazerAnalogModTapAssignment>(current.Entries.Count + defaults.Count);
        foreach (var entry in current.Entries)
        {
            if (entry.KeyId == 0 || !seen.Add(entry.KeyId))
            {
                continue;
            }

            if (defaults.TryGetValue(entry.KeyId, out var fallback))
            {
                remaining.Remove(entry.KeyId);
                result.Add(new RazerAnalogModTapAssignment(
                    entry.KeyId,
                    enabled,
                    entry.KeyCode == 0 ? fallback.KeyCode : entry.KeyCode,
                    entry.HoldTime == 0 ? fallback.HoldTime : entry.HoldTime));
            }
            else
            {
                result.Add(entry);
            }
        }

        foreach (var keyId in GetKeyIds(productId, layoutId))
        {
            if (remaining.Remove(keyId))
            {
                result.Add(defaults[keyId]);
            }
        }

        if (result.Count > RazerAnalogKeyProtocol.MaxModTapAssignments)
        {
            throw new InvalidDataException("Mod Tap readback contains more assignments than the protocol supports.");
        }

        return result;
    }

    public static bool AreEquivalent(
        IReadOnlyList<RazerAnalogModTapAssignment> left,
        IReadOnlyList<RazerAnalogModTapAssignment> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var rightByKey = new Dictionary<byte, RazerAnalogModTapAssignment>(right.Count);
        foreach (var entry in right)
        {
            if (entry.KeyId == 0 || !rightByKey.TryAdd(entry.KeyId, entry))
            {
                return false;
            }
        }

        var leftKeys = new HashSet<byte>();
        foreach (var entry in left)
        {
            if (!leftKeys.Add(entry.KeyId) ||
                !rightByKey.TryGetValue(entry.KeyId, out var expected) ||
                expected != entry)
            {
                return false;
            }
        }

        return true;
    }
}
