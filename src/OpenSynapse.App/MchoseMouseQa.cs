#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App;

internal static class MchoseMouseQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        DevicePackImportQa.RejectProtocol("mchose-l7-usb", "500,", "250,", "mchose-layout");
        DevicePackImportQa.RejectProtocol("mchose-l7-rf", "\"rf\"", "\"common\"", "mchose-link");
        DevicePackImportQa.RejectProtocol("mchose-g3-v2", "\"common\"", "\"usb\"", "mchose-link");
        DevicePackImportQa.RejectProtocol("mchose-g3-v2", "\"battery\": 48", "\"battery\": 49", "mchose-layout");
        foreach (var (name, active, rate) in new[] { ("g3-v2", 3, 250), ("l7-usb", 2, 1000), ("l7-rf", 6, 8000) })
        {
            var pack = await qa.ImportAsync("mchose-" + name);
            var state = pack.Fixtures.Single(f => f.Id == "read").State!;
            if (state.Stages is not { Stages.Length: 6 } table || table.ActiveStage != active || state.PollingRate != rate ||
                table.Stages[5].Y != (name == "g3-v2" ? 12000 : 25500)) throw new InvalidOperationException(name);
            var reader = pack.OfflineProtocol!;
            if (name == "g3-v2")
            {
                OfflineMouseQa.Reject(() => reader.Replay(_ => []), "g3.header");
                OfflineMouseQa.Reject(() => reader.Replay(request =>
                {
                    request[0] = 0xAA;
                    request[8] = 101;
                    return request;
                }), "mchose.power");
            }
            else CheckFeature((DeclarativeHidProtocol)reader, name == "l7-usb" ? 3 : 4);
        }
    }

    private static void CheckFeature(DeclarativeHidProtocol reader, int selected)
    {
        var battery = Convert.FromHexString("11F9ACAD4FFFFEFDF3FAF7B6FEFFFFFFFFFFFFFFFF");
        OfflineMouseQa.Reject(() => reader.Replay(_ => battery[..^1]), "l7.header");
        byte code = 0xEF; // Decoded 0x10: 500 Hz, stage zero.
        byte[] Reply(byte[] request)
        {
            if (request[0] == 0x11) return battery;
            request[selected] = code;
            (request[6], request[7], request[18]) = (0x6F, 0xFE, 0xFE); // One 400-DPI stage, Y=0 mirrors X.
            return request;
        }
        var state = reader.Replay(Reply);
        if (state is not { BatteryPercent: 73, Charging: true, PollingRate: 500, Stages.ActiveStage: 1 } ||
            state.Stages.Stages.Single() != new PackDpiStage(1, 400, 400) || battery[1] != 0xF9)
            throw new InvalidOperationException("L7 inverted link fields or reply ownership");
        OfflineMouseQa.Reject(() => reader.EncodeRate(request =>
        {
            var reply = Reply(request);
            if (reply.Length == 65) reply[selected == 3 ? 4 : 3] = 0x9F;
            return reply;
        }, 500), "mchose.other-rate");
        code = 0x9F;
        OfflineMouseQa.Reject(() => reader.Replay(Reply), "mchose.config");
        battery[12] = 0xFD;
        OfflineMouseQa.Reject(() => reader.Replay(Reply), "mchose.power");
    }
}
#endif
