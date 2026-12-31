using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class RazerDeviceRegistry
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, CapabilityContract>> FamilyCapabilities;
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> FamilyRequiredCapabilities;

    internal static HidFeatureCommand Command(string family, string capability)
    {
        var contract = FamilyCapabilities[family][capability];
        return new(contract.DataSize, contract.CommandClass, contract.CommandId);
    }

    // Only embedded contracts define the allowlist. Device manifests can select but never add commands.
    static RazerDeviceRegistry()
    {
        string[] families = ["blade-710", "blade-710-chroma", "blade-671", "blade-597", "viper-184"];
        var contracts = families.ToDictionary(f => f, _ => new Dictionary<string, CapabilityContract>(StringComparer.Ordinal));
        var required = families.ToDictionary(f => f, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var entry in TrustedHidData.Load("razer-families").Array(1, 256))
        {
            entry.Object("capability", "command", "thermalCommand", "miscCommand", "arguments", "allowRemainingPacketsMismatch",
                "allowZeroTransactionId", "required", "optional");
            var id = entry["capability"].Identifier();
            if (!CapabilityIds.All.Contains(id) || new[] { "command", "thermalCommand", "miscCommand" }.Count(entry.Has) != 1 ||
                (!entry.Has("required") && !entry.Has("optional")))
                throw entry.Error("invalid family contract");
            var command = entry.Has("command") ? HidFeatureCommand.Parse(entry["command"]) :
                entry.Has("miscCommand") ? RazerHidMouseProtocol.Misc[entry["miscCommand"].Text()] :
                BladeThermalWire.Read(entry["thermalCommand"].Text());
            var arguments = entry.Has("arguments") ? entry["arguments"].Text() : "";
            if (ParseBytes(arguments, id).Length > command.Size) throw entry.Error("arguments exceed command size");
            var contract = new CapabilityContract(command.Size, command.Class, command.Id, arguments,
                entry.Has("allowRemainingPacketsMismatch") && entry["allowRemainingPacketsMismatch"].Boolean(),
                entry.Has("allowZeroTransactionId") && entry["allowZeroTransactionId"].Boolean());
            Add("required", true);
            Add("optional", false);

            void Add(string key, bool mandatory)
            {
                if (!entry.Has(key)) return;
                foreach (var item in entry[key].Array(1, families.Length))
                {
                    var family = item.Identifier();
                    if (!contracts.TryGetValue(family, out var allowed) || !allowed.TryAdd(id, contract))
                        throw item.Error("unknown family or duplicate capability");
                    if (mandatory) required[family].Add(id);
                }
            }
        }

        // This reserved family admits no external commands.
        contracts.Add("razer-hid-standard", new(StringComparer.Ordinal));
        required.Add("razer-hid-standard", new(StringComparer.Ordinal));
        FamilyCapabilities = contracts.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<string, CapabilityContract>)p.Value);
        FamilyRequiredCapabilities = required.ToDictionary(p => p.Key, p => (IReadOnlySet<string>)p.Value);
    }
}
