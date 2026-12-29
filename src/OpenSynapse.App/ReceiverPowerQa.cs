#if DEBUG
namespace OpenSynapse.App;

internal static class ReceiverPowerQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("compx-atk", "sum55", "sum8", "unsupported-value");
        DevicePackImportQa.RejectProtocol("mchose-keys", "\"statusOffset\": 6", "\"statusOffset\": 5", "power-layout");
        foreach (var sample in new[] { "compx-atk", "compx-atk-x", "compx-atk-a", "compx-atk-u", "compx-vxe",
            "compx-vgn", "compx-esports", "compx-keys", "mchose-keys", "vgn-keys" })
        {
            var pack = await qa.ImportAsync(sample);
            var example = pack.Fixtures.Single(f => f.Id == "battery");
            if (!pack.Capabilities.Battery || example.State?.BatteryPercent is null && example.Keyboard?.Percent is null)
                throw new InvalidOperationException(sample + " battery");
        }
    }
}
#endif
