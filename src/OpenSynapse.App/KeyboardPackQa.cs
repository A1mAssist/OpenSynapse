#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App;

internal static class KeyboardPackQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("rog-falchion", "\"percentOffset\": 11", "\"percentOffset\": 9", "battery-offset");
        DevicePackImportQa.RejectProtocol("rog-falchion-omni", "\"reportId\": 2", "\"reportId\": 3", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-falchion-omni", "\"length\": 64", "\"length\": 65", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-claymore", "\"staticSpeed\": 8", "\"staticSpeed\": 9", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-azoth", "\"percentOffset\": 6,", "", "missing-battery-offset");
        foreach (var name in new[] { "azoth", "azoth-omni", "falchion", "falchion-omni", "claymore", "strix" })
        {
            var pack = await qa.ImportAsync("rog-" + name);
            if (pack.Fixtures.Single(f => f.Id == "read").Keyboard is not { Profile: 1 } state ||
                state.Percent.HasValue != pack.Capabilities.Battery || name == "falchion-omni" && state.Percent != 52 ||
                !pack.Fixtures.Any(f => f.Id == "set-profile") || !pack.Fixtures.Any(f => f.Id == "set-static"))
                throw new InvalidOperationException(name + " keyboard vectors");
            if (name == "azoth" && pack.Fixtures.Single(f => f.Id == "second-slot").Keyboard is not
                { Profile: 2, Percent: 77, Charging: true }) throw new InvalidOperationException("ROG slot numbering");
        }
        DevicePackImportQa.RejectProtocol("via-akko", "[0, 0, 3]", "[0, 0, 2]", "duplicate-cell");
        DevicePackImportQa.RejectProtocol("via-akko", "[0, 0, 3]", "[0, 32, 3]", "integer-range");
        DevicePackImportQa.RejectProtocol("via-akko", "\"cells\":", "\"writeKey\": 5, \"cells\":", "unknown-field");
        var targets = new HashSet<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "DevicePackQa"), "via-*"))
        {
            var pack = await qa.ImportAsync(Path.GetFileName(folder));
            if (pack.Fixtures.Single(f => f.Id == "read").Keyboard is not { Layers: 4, Keys: [{ Code: 41 }, { Code: 0x1234 }, { Code: 0 }] } read ||
                !pack.Fixtures.Any(f => f.Id == "set-key") || pack.Matches.Any(m => !targets.Add(m.Model!)))
                throw new InvalidOperationException(pack.Id + " matrix");
            if (Path.GetFileName(folder) == "via-akko")
            {
                var earlier = pack.Fixtures.Single(f => f.Id == "v12").Keyboard;
                if (earlier is not { ViaVersion: 12, Layers: 4, Keys: [_, { Column: 2, Code: 0x1234 }, { Column: 3, Code: 0 }] } ||
                    ReferenceEquals(read.Keys, earlier.Keys)) throw new InvalidOperationException("VIA v12 address, word order or snapshot isolation");
            }
        }
        if (targets.Count != 224) throw new InvalidOperationException("VIA target coverage");
    }
}
#endif
