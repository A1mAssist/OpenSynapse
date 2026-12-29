#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App;

internal static class KeyboardPackQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("rog-falchion", "\"percentOffset\": 11", "\"percentOffset\": 9", "battery-offset");
        DevicePackImportQa.RejectProtocol("rog-falchion-omni", "\"reportId\": 2", "\"reportId\": 3", "keyboard-layout");
        foreach (var name in new[] { "azoth", "azoth-omni", "falchion", "falchion-omni", "claymore", "strix" })
        {
            var pack = await qa.ImportAsync("rog-" + name);
            if (pack.Fixtures.Single(f => f.Id == "read").Keyboard is not { Profile: 1 } state ||
                state.Percent.HasValue != pack.Capabilities.Battery || name == "falchion-omni" && state.Percent != 52 ||
                !pack.Fixtures.Any(f => f.Id == "set-profile") || !pack.Fixtures.Any(f => f.Id == "set-static"))
                throw new InvalidOperationException(name + " keyboard vectors");
        }
    }
}
#endif
