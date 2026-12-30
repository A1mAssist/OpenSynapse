#if DEBUG
using System.Text.Json.Nodes;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyFamilyContracts()
    {
        Check(RazerProductAliases.Canonical(0x0A75) == 0x0A74 && !RazerProductAliases.IsWirelessAlias(0x0A75) &&
            RazerProductAliases.Canonical(0x0A78) == 0x0A74 && RazerProductAliases.IsWirelessAlias(0x0A78),
            "alternate wired gamepad vs receiver");
        Check(RazerProductAliases.Canonical(0x02CA) == 0x02CC && RazerProductAliases.IsBleAlias(0x02CA) &&
            RazerProductAliases.IsWirelessAlias(0x02CA) && !RazerProductAliases.IsBleAlias(0x02C9) &&
            RazerProductAliases.Canonical(0x00E4) == 0x00E2 && !RazerProductAliases.IsBleAlias(0x00E4),
            "BLE keyboard route is not a generic wireless route");
        Check(RazerProductAliases.Canonical(0xFFFF) == 0xFFFF && !RazerProductAliases.IsWirelessAlias(0xFFFF),
            "unknown identity remains independent");
        var registry = RazerDeviceRegistry.BuiltIn;
        foreach (var (name, allowed, required) in new[]
        {
            ("blade-710", 44, 32), ("blade-710-chroma", 44, 30), ("blade-671", 44, 8),
            ("blade-597", 24, 7), ("viper-184", 25, 19), ("razer-hid-standard", 0, 0),
        })
        {
            Check(RazerDeviceRegistry.Families[name].Count == allowed &&
                RazerDeviceRegistry.FamilyRequirements[name].Count == required, "family contract " + name);
        }
        Check(!RazerDeviceRegistry.FamilyContractContains("blade-597", CapabilityIds.CurrentFanRpmGet) &&
            !RazerDeviceRegistry.FamilyRequirements["blade-710-chroma"].Contains(CapabilityIds.StartupAnimationSet),
            "Blade 0233 tachometer and optional startup animation");
        var viper = registry.Find(0x1532, 0x00B8)!;
        using var stream = typeof(RazerDeviceRegistry).Assembly.GetManifestResourceStream(viper.SourceName)!;
        var manifest = JsonNode.Parse(stream)!;
        var capabilities = manifest["capabilities"]!.AsObject();
        capabilities.Remove(CapabilityIds.SurfaceLiftSet);
        Check(RazerDeviceRegistry.LoadJson([manifest.ToJsonString()]).Manifests.Count == 1, "optional lift command");
        var dpi = capabilities[CapabilityIds.CurrentDpiSet]!;
        foreach (var (field, value) in new[] { ("commandId", "85"), ("transactionId", "00"), ("arguments", "01") })
        {
            var original = dpi[field]!.GetValue<string>();
            dpi[field] = value;
            Reject();
            dpi[field] = original;
        }
        capabilities.Remove(CapabilityIds.CurrentDpiSet);
        Reject();

        void Reject()
        {
            try { RazerDeviceRegistry.LoadJson([manifest.ToJsonString()]); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Unexpected Viper manifest admission");
        }
    }
}
#endif
