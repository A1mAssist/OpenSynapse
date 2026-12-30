using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Macros;

/// <summary>Physical link IDs with verified onboard macro slots. Do not inherit from sibling devices.</summary>
public static class RazerOnboardMacroDevices
{
    public static readonly IReadOnlySet<ushort> Keyboards, Mice, Products;

    static RazerOnboardMacroDevices()
    {
        var entries = TrustedHidData.Products(RazerOnboardMacroProtocol.Definition["products"],
            row => row.Object("category", "ids")["category"].Text() switch
            {
                "keyboard" => true, "mouse" => false, _ => throw row.Error("unknown-category"),
            });
        Keyboards = entries.Where(pair => pair.Value).Select(pair => pair.Key).ToFrozenSet();
        Mice = entries.Where(pair => !pair.Value).Select(pair => pair.Key).ToFrozenSet();
        Products = entries.Keys.ToFrozenSet();
    }
}
