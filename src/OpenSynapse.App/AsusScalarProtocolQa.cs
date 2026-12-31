#if DEBUG
using OpenSynapse.Core.DevicePacks;
using static OpenSynapse.App.OfflineMouseQa;

namespace OpenSynapse.App;

internal static class AsusScalarProtocolQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        // Independent examples: two-byte rows for 400, 800, 1600 and 3200, followed by rate code 1.
        const string step50 = "07000F001F003F00", step100 = "030007000F001F00";
        await Check("rog-fixed-4", step100, selectable: false);
        await Check("rog-quarters-4", step100, battery: 75, selectable: false);
        await Check("rog-impact-ii", step100);
        await Check("rog-impact-iii", step50);
        await Check("rog-gladius-iii", step50);
        await Check("rog-gladius-iii-wireless", step50, battery: 47);
        await Check("tuf-m3", step100);
        await Check("tuf-m3-gen2", step50, colors: true);
        await Check("tuf-m4-air", step100);
        await Check("tuf-m4-wireless", step100, battery: 47);
        await Check("rog-spatha-x", step50, battery: 47, colors: true);
        await Check("harpe-mini-core", step50, count: 3, colors: true);
        await Check("md301", step50, count: 3, battery: 47);
        await Check("md200", step50, count: 2, battery: 47);
        await Check("rog-evolve", step100, count: 2);
        await Check("rog-pugio", step50, count: 2, legacy: true);
        await Check("rog-strix-carry", step50, count: 2, legacy: true, battery: 75, selectable: false);
        await Check("rog-gladius-ii", step100, count: 2, legacy: true);
        await Check("rog-gladius-ii-origin", step100, count: 2, legacy: true);
        await Check("rog-gladius-ii-wireless", step100, count: 2, legacy: true, battery: 75);
        await Check("rog-strix-impact", step50, count: 2, legacy: true);
        await Check("tuf-m5", step100, count: 2, legacy: true);

        DevicePackImportQa.RejectProtocol("asus-md301", "offset\": 13", "offset\": 10", "scalar-page");
        DevicePackImportQa.RejectProtocol("asus-md301", "u16le", "u16le-xy", "unsupported-value");
        DevicePackImportQa.RejectProtocol("asus-tuf-m3-gen2", "stage0", "stage1", "unsupported-value");
        DevicePackImportQa.RejectProtocol("asus-rog-strix-carry", "quarters\": 7", "quarters\": 7, \"percent\": 5", "battery-unit");

        async Task Check(string name, string dpi, int count = 4, bool legacy = false, int? battery = null,
            bool selectable = true, bool colors = false)
        {
            var sample = "asus-" + name;
            var pack = await qa.ImportAsync(sample);
            var codec = (DeclarativeHidProtocol)pack.OfflineProtocol!;
            var zero = name == "tuf-m3-gen2";
            var carry = name == "rog-strix-carry";
            var length = name == "harpe-mini-core" ? 64 : 65;
            var pages = 0;
            byte[] Reply(byte[] request)
            {
                if (request.Length != length || request[4..].Any(b => b != 0)) throw new InvalidOperationException(sample);
                var data = new byte[length];
                request.AsSpan(0, 4).CopyTo(data);
                switch (request[..4])
                {
                    case [0, 18, 7, 0] when battery.HasValue:
                        data[carry ? 7 : 5] = (byte)(battery == 75 ? 3 : 47);
                        break;
                    case [0, 18, 0, 0]:
                        data[carry ? 11 : 12] = (byte)(zero ? 1 : 2);
                        data[19] = 3;
                        break;
                    case [0, 18, 4, 0]:
                        pages++;
                        Convert.FromHexString(dpi[..(count * 4)]).CopyTo(data, 5);
                        data[legacy ? 9 : 13] = (byte)(legacy ? 1 : 0x61);
                        break;
                    case [0, 18, 4, 3] when colors: data[5] = 255; break;
                    default: throw new InvalidOperationException(sample + " unexpected page");
                }
                return data;
            }
            var result = codec.Replay(Reply);
            if (pages != 1 || result.PollingRate != 250 || result.BatteryPercent != battery ||
                result.Stages is not { ActiveStage: 2 } table || table.Stages.Length != count ||
                !table.Stages.Select(s => s.X).SequenceEqual(new[] { 400, 800, 1600, 3200 }.Take(count)) ||
                table.Stages.Any(s => s.X != s.Y) || table.Colors.Length != (colors ? count : 0))
                throw new InvalidOperationException(sample + " decoded performance");
            var (rate, commit) = codec.EncodePolling(250);
            if (rate[..6] is not [0, 81, 49, _, 0, 1] || rate[3] != (legacy && name != "rog-pugio" ? 2 : 4) ||
                commit[..3] is not [0, 80, 3]) throw new InvalidOperationException(sample + " rate code");
            if (!selectable) Reject(() => codec.EncodeSelection(table, 1), "stage");
            else if (codec.EncodeSelection(table, 1).Change[5] != (zero ? 0 : 1))
                throw new InvalidOperationException(sample + " stage base");

            PackMouseState Alter(int command, int index, byte value) => codec.Replay(request =>
            {
                var data = Reply(request);
                if (request[2] == command && request[3] == 0) data[index] = value;
                return data;
            });
            if (legacy) Reject(() => Alter(4, 9, 0x61), "rog.rate");
            if (battery == 75) Reject(() => Alter(7, carry ? 7 : 5, 5), "rog.battery");
            if (zero) Reject(() => Alter(0, 12, 255), "rog.profile");
            if (name == "rog-spatha-x")
            {
                Reject(() => Alter(4, 13, 0), "rog.rate");
                Reject(() => codec.EncodePolling(125), "hz");
            }
            if (name == "md200") Reject(() => Alter(4, 13, 2), "rog.rate");
            if (name == "md301" || carry)
                await qa.ShowAsync(pack, Reply, sample, m => m.BatteryPercent == battery && m.DpiStages.Count == count &&
                    m.DpiStages[1].IsActive && m.PollingRateText == "250 Hz");
        }
    }
}
#endif
