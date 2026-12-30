#if DEBUG
namespace OpenSynapse.App;

internal static class MchoseMouseQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("mchose-l7-usb", "500,", "250,", "mchose-layout");
        foreach (var (name, active, rate) in new[] { ("g3-v2", 3, 250), ("l7-usb", 2, 1000), ("l7-rf", 6, 8000) })
        {
            var pack = await qa.ImportAsync("mchose-" + name);
            var state = pack.Fixtures.Single(f => f.Id == "read").State!;
            if (state.Stages is not { Stages.Length: 6 } table || table.ActiveStage != active || state.PollingRate != rate ||
                table.Stages[5].Y != (name == "g3-v2" ? 12000 : 25500)) throw new InvalidOperationException(name);
        }
    }
}
#endif
