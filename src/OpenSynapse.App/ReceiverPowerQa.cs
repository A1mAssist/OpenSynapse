#if DEBUG
namespace OpenSynapse.App;

internal static class ReceiverPowerQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("compx-atk", "hid-report-v1", "hid-report-v2", "unsupported-value");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"type\": \"sum8\"", "\"type\": \"script\"", "unsupported-value");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"offset\": 6", "\"offset\": 17", "integer-range");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"offset\": 6", "\"offset\": 1", "overlap");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"offset\": 7", "\"offset\": 6", "overlap");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"value\": 85", "\"value\": 256", "integer-range");
        DevicePackImportQa.RejectProtocol("compx-atk", "\"checksum\":", "\"script\":", "unknown-field");
        DevicePackImportQa.RejectProtocol("mchose-keys", "\"statusOffset\": 6", "\"statusOffset\": 5", "power-layout");
        DevicePackImportQa.RejectProtocol("vgn-keys", "\"offset\": 5", "\"offset\": 19", "overlap");
        DevicePackImportQa.RejectProtocol("vgn-keys", "\"mask\": 240", "\"mask\": 160", "contiguous-bits-required");
        DevicePackImportQa.RejectProtocol("vgn-keys", "\"min\": 1", "\"min\": 2", "integer-range");
        foreach (var sample in new[] { "compx-atk", "compx-atk-x", "compx-atk-a", "compx-atk-u", "compx-vxe",
            "compx-vgn", "compx-esports", "compx-keys", "mchose-keys", "vgn-keys" })
        {
            var pack = sample is "compx-atk" or "compx-keys"
                ? await qa.ImportAsync(sample, DevicePackImportQa.Sample(sample), percent: 75)
                : await qa.ImportAsync(sample);
            var example = pack.Fixtures.Single(f => f.Id == "battery");
            if (!pack.Capabilities.Battery || example.State?.BatteryPercent is null && example.Keyboard?.Percent is null)
                throw new InvalidOperationException(sample + " battery");
        }
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_HID_QA_PACK") is { Length: > 0 } external)
            await qa.ImportAsync("hid-post-build", external, percent: 62);
    }
}
#endif
