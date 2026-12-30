using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Core.Devices;

/// <summary>
/// Connection identities that Windows enumerates for a model whose canonical PID owns the
/// manifest, the device page and the lighting data. Razer's own
/// <c>DeviceManifest_&lt;pid&gt;_0.json</c> declares both sides through
/// <c>wiredProductId</c> and <c>dongleProductId</c> / <c>bleProductId</c>; product bundles
/// also declare alternate wired IDs. These aliases belong to products this app already drives.
/// </summary>
public static class RazerProductAliases
{
    private static readonly FrozenDictionary<ushort, ushort> CanonicalProductIds;
    private static readonly FrozenSet<ushort> WiredAlternates, BleProductIds;

    static RazerProductAliases()
    {
        var aliases = new Dictionary<ushort, ushort>();
        var wired = new HashSet<ushort>();
        var ble = new HashSet<ushort>();
        foreach (var row in TrustedHidData.Load("razer-identities").Array(1, 512))
        {
            row.Object("pid", "model", "link");
            var id = row["pid"].HexId();
            if (!aliases.TryAdd(id, row["model"].HexId())) throw row.Error("duplicate alias");
            switch (row["link"].Text())
            {
                case "wired": wired.Add(id); break;
                case "wireless": break;
                // Only these keyboards use the BLE page instead of the 91-byte keyboard path.
                case "ble-keyboard": ble.Add(id); break;
                default: throw row["link"].Error("unknown link");
            }
        }
        if (aliases.Values.Any(aliases.ContainsKey)) throw new InvalidOperationException("Alias must point to a canonical PID.");
        CanonicalProductIds = aliases.ToFrozenDictionary();
        WiredAlternates = wired.ToFrozenSet();
        BleProductIds = ble.ToFrozenSet();
    }

    /// <summary>The wired PID that owns the model's capabilities, or the PID itself.</summary>
    public static ushort Canonical(ushort productId) =>
        CanonicalProductIds.TryGetValue(productId, out var canonical) ? canonical : productId;

    internal static IReadOnlyDictionary<ushort, ushort> Aliases => CanonicalProductIds;

    /// <summary>True when the PID is a wireless sibling of a wired model.</summary>
    public static bool IsWirelessAlias(ushort productId) =>
        CanonicalProductIds.ContainsKey(productId) && !WiredAlternates.Contains(productId);

    /// <summary>True when the PID is the Bluetooth LE sibling handled by the BLE page.</summary>
    public static bool IsBleAlias(ushort productId) => BleProductIds.Contains(productId);
}
