#if DEBUG
using OpenSynapse.Core.DevicePacks;
using static OpenSynapse.App.OfflineMouseQa;

namespace OpenSynapse.App;

internal static class AsusRogProtocolQa
{
    internal static (byte[] Change, byte[] Commit) EncodeSelection(this DeclarativeHidProtocol codec, PackStageTable baseline, byte stage)
    {
        var frames = codec.EncodeStage(baseline, stage, NoQuery);
        if (frames.Length != 2) throw new InvalidOperationException("expected a change and commit");
        return (frames[0], frames[1]);
    }

    internal static (byte[] Change, byte[] Commit) EncodePolling(this DeclarativeHidProtocol codec, int hz)
    {
        var frames = codec.EncodeRate(NoQuery, hz);
        if (frames.Length != 2) throw new InvalidOperationException("expected a change and commit");
        return (frames[0], frames[1]);
    }

    private static byte[] NoQuery(byte[] _) => throw new InvalidOperationException("Unexpected preparation query");

    private const string Harpe = "asus-harpe-ii-ace";

    // Only the fields needed to reconstruct the published Harpe II Ace cable example.
    private static byte[] Reply(byte[] request)
    {
        if (request.Length is not (64 or 65) || request[4..].Any(b => b != 0))
            throw new InvalidOperationException("Unexpected ROG frame");
        var data = new byte[request.Length];
        request.AsSpan(0, 4).CopyTo(data);
        switch (request[..4])
        {
            case [0, 0x12, 7, 0]: (data[5], data[10]) = (47, 1); break;
            case [0, 0x12, 0, 0]: (data[12], data[19]) = (3, 4); break;
            case [0, 0x12, 4, 2]: Convert.FromHexString("070007000F000F00170017003F003F00").CopyTo(data, 5); break;
            case [0, 0x12, 4, 3]: Convert.FromHexString("FF0000FF00FF0000FF00FF00").CopyTo(data, 5); break;
            case [0, 0x12, 4, 0]: data[13] = 0x63; break;
            default: throw new InvalidOperationException("Unexpected ROG command");
        }
        return data;
    }

    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        var pack = await qa.ImportAsync(Harpe);
        var codec = (DeclarativeHidProtocol)pack.OfflineProtocol!;
        PackMouseState Read(int changeAt = -1, int offset = 0, byte value = 0)
        {
            var step = 0;
            var state = codec.Replay(request =>
            {
                if (request.Length != 64) throw new InvalidOperationException("Harpe packet length");
                var data = Reply(request);
                if (step++ == changeAt) data[offset] = value;
                return data;
            });
            if (step != 6) throw new InvalidOperationException("Missing profile recheck");
            return state;
        }
        var state = Read();
        if (state is not { BatteryPercent: 47, Charging: true, PollingRate: 1000, Stages.ActiveStage: 3 } ||
            !state.Stages.Stages.Select(s => s.X).SequenceEqual([400, 800, 1200, 3200]))
            throw new InvalidOperationException("Harpe II cable sample");
        var table = state.Stages;
        var (select, commit) = codec.EncodeSelection(table, 4);
        var (poll, save) = codec.EncodePolling(500);
        if (select.Length != 64 || select[..6] is not [0, 0x51, 0x31, 9, 0, 4] || select[6..].Any(b => b != 0) ||
            poll[..6] is not [0, 0x51, 0x31, 4, 0, 2] || commit[..3] is not [0, 0x50, 3] || !commit.SequenceEqual(save) ||
            Read(4, 13, 2).PollingRate != 500 || codec.EncodeSelection(table, 3).Change[5] != 3 ||
            codec.EncodePolling(1000).Change[5] != 3 || Read(4, 13, 6).PollingRate != 8000)
            throw new InvalidOperationException("ROG selection, rate or commit");
        var changed = codec.Replay(request =>
        {
            var data = Reply(request);
            if (request[2] == 0) data[12] = 4;
            if (request[3] == 2) Convert.FromHexString("47034703").CopyTo(data, 17);
            return data;
        });
        if (changed.Stages is not { ActiveStage: 4 } selected || selected.Stages[3].X != 42000)
            throw new InvalidOperationException("ROG u16le or selected stage");
        Reject(() => codec.EncodeSelection(table, 5), "stage");
        Reject(() => codec.EncodePolling(333), "hz");
        Reject(() => codec.Replay(request => Reply(request)[..63]), "rog.length");
        Reject(() => Read(0, 0, 3), "rog.header");
        Reject(() => Read(0, 5, 101), "rog.battery");
        Reject(() => Read(0, 10, 2), "rog.battery");
        Reject(() => Read(1, 12, 0), "rog.profile");
        Reject(() => Read(1, 19, 2), "rog.profile");
        Reject(() => Read(2, 3, 3), "rog.header");
        Reject(() => Read(2, 5, 0), "rog.dpi");
        Reject(() => Read(2, 7, 15), "rog.dpi");
        Reject(() => Read(3, 3, 2), "rog.header");
        Reject(() => Read(4, 13, 7), "rog.rate");
        Reject(() => Read(5, 11, 1), "rog.profile-changed");
        Reject(() => Read(5, 12, 4), "rog.profile-changed");
        DevicePackImportQa.RejectProtocol(Harpe, "[0, 18, 7]", "[0, 81, 7]", "report-or-command");
        DevicePackImportQa.RejectProtocol(Harpe, "u16le-xy", "u16be-xy", "unsupported-value");
        DevicePackImportQa.RejectProtocol(Harpe, "charging\": 10", "charging\": 5", "overlap");
        await qa.ShowAsync(pack, Reply, Harpe, m => m.BatteryPercent == 47 && m.ChargingText.Length != 0 &&
            m.DpiStages.Count == 4 && m.DpiStages[1].StageBrush.Color is { R: 255, G: 0, B: 255 } &&
            m.SummaryText.Contains("1200 × 1200") && m.PollingRateText == "1000 Hz");

        const string report = "asus-harpe-hid-report";
        var declared = await qa.ImportAsync(report);
        if (declared.OfflineProtocol is not DeclarativeHidProtocol hid ||
            hid.Replay(Reply) is not { BatteryPercent: 47, Charging: true, PollingRate: 1000, Stages: { } declaredTable } ||
            !table.Matches(declaredTable) || !table.Colors.SequenceEqual(declaredTable.Colors))
            throw new InvalidOperationException("Harpe read replay must use the shared HID engine");
        Reject(() => hid.Replay(request =>
        {
            var data = Reply(request);
            if (request is [0, 18, 4, 0, ..]) data[13] = 0x67;
            return data;
        }), "response.hz");
        foreach (var (step, offset, value, reason) in new[] {
            (1, 19, (byte)0, "response.profile"), (2, 3, (byte)3, "response.equals[3]"),
            (2, 7, (byte)15, "response.dpi"), (5, 11, (byte)1, "response.profile-changed"),
            (5, 12, (byte)4, "response.profile-changed"), (5, 19, (byte)3, "response.profile-changed") })
        {
            var index = 0;
            Reject(() => hid.Replay(request =>
            {
                var data = Reply(request);
                if (index++ == step) data[offset] = value;
                return data;
            }), reason);
        }
        DevicePackImportQa.RejectProtocol(report, "\"offset\":13", "\"offset\":3", "overlap");
        DevicePackImportQa.RejectProtocol(report, "\"code\":4", "\"code\":3", "duplicate");
        DevicePackImportQa.RejectProtocol(report, "\"slotOffset\":11", "\"slotOffset\":12", "overlap");
        DevicePackImportQa.RejectProtocol(report, "\"verifyStep\": 4", "\"verifyStep\": 1", "integer-range");
        DevicePackImportQa.RejectProtocol(report, "\"input\": { \"offset\": 5", "\"input\": { \"offset\": 0", "integer-range");
        await qa.ShowAsync(declared, Reply, report, m => m.BatteryPercent == 47 && m.ChargingText.Length != 0 &&
            m.DpiStages.Count == 4 && m.DpiStages[2].IsActive &&
            m.DpiStages[1].StageBrush.Color is { R: 255, G: 0, B: 255 } && m.PollingRateText == "1000 Hz");

        foreach (var length in new[] { 64, 65 })
        {
            var variant = await qa.ImportAsync("asus-rog-xy-" + length);
            var other = (DeclarativeHidProtocol)variant.OfflineProtocol!;
            var sample = other.Replay(request =>
            {
                if (request.Length != length) throw new InvalidOperationException("ROG variant length");
                var data = Reply(request);
                if (request[2] == 0) (data[12], data[19]) = (2, (byte)(length == 64 ? 2 : 0));
                return data;
            });
            if (sample.Stages?.Stages.Length != (length == 64 ? 2 : 4)) throw new InvalidOperationException("ROG count");
            Reject(() => other.EncodePolling(2000), "hz");
        }
        await CheckLinksAsync(qa);
    }

    private static async Task CheckLinksAsync(OfflineMouseQa qa)
    {
        await Link("rog-chakram-x-wired", 0, fast: true);
        await Link("rog-chakram-x-rf", 0);
        await Link("tx-mini", 0, colors: false);
        await Link("rog-xy-rf", 0);
        await Link("rog-omni-4", 3);
        await Link("rog-omni-variable", 3, variable: true);
        await Link("rog-booster-4", 3, fast: true);
        await Link("rog-booster-variable", 3, variable: true, fast: true);
        await Link("harpe-ii-speednova", 3, variable: true, fast: true);
        await Link("harpe-ii-extreme", 3, variable: true, fast: true);
        const string omni = "asus-rog-omni-4";
        DevicePackImportQa.RejectProtocol(omni, "[3, 80, 3]", "[0, 80, 3]", "report-or-command");
        DevicePackImportQa.RejectProtocol(omni, "[3, 18, 4, 0]", "[0, 18, 4, 0]", "report-or-command");
        DevicePackImportQa.RejectProtocol(omni, "length\": 64", "length\": 65", "report-id");

        async Task Link(string slug, byte report, bool colors = true, bool fast = false, bool variable = false)
        {
            var sample = "asus-" + slug;
            var pack = await qa.ImportAsync(sample);
            var codec = (DeclarativeHidProtocol)pack.OfflineProtocol!;
            var extreme = slug == "harpe-ii-extreme";
            var length = report == 3 ? 64 : 65;
            byte[] Read(byte[] request)
            {
                if (request[0] != report || request.Length != length || !colors && request[3] == 3)
                    throw new InvalidOperationException(sample + " unexpected report");
                var unnumbered = request.ToArray();
                if (request is [3, 0x7D, 0x20, 2, ..])
                {
                    unnumbered[5] = 1;
                    return unnumbered;
                }
                unnumbered[0] = 0;
                var data = Reply(unnumbered);
                data[0] = report;
                if (request[2] == 7) (data[5], data[10]) = (80, 0);
                if (request[2] == 0 && !extreme) data[19] = 3;
                if (extreme && request[3] == 2)
                    Convert.FromHexString("8F018F011F031F03AF04AF04E7FDE7FD").CopyTo(data, 5);
                return data;
            }
            var state = codec.Replay(Read);
            if (state is not { BatteryPercent: 80, Charging: false, Stages: { ActiveStage: 3 } table, PollingRate: 1000 } ||
                table.Stages.Length != (variable && !extreme ? 3 : 4) || table.Stages[2].X != 1200 ||
                extreme && table.Stages[3].X != 65000 || table.Colors.IsEmpty == colors)
                throw new InvalidOperationException(sample + " XY variant");
            var (change, commit) = codec.EncodePolling(fast ? 8000 : 1000);
            if (change.Length != length || change[0] != report || change[5] != (fast ? 6 : 3) ||
                commit[0] != report || codec.EncodeSelection(table, 1).Change[0] != report)
                throw new InvalidOperationException(sample + " inconsistent report ID or rate");
            Array.Clear(change);
            Array.Clear(commit);
            var fresh = codec.EncodePolling(1000);
            if (fresh.Change[5] != 3 || fresh.Commit[1] != 0x50)
                throw new InvalidOperationException(sample + " leaked mutated report templates");
            if (!fast) Reject(() => codec.EncodePolling(2000), "hz");
            if (slug.StartsWith("rog-chakram")) Reject(() => codec.EncodePolling(125), "hz");
            Reject(() => codec.Replay(request =>
            {
                var response = Read(request);
                response[0] ^= 3;
                return response;
            }), "rog.header");
            if (slug == "harpe-ii-speednova")
                await qa.ShowAsync(pack, Read, sample, m => m.BatteryPercent == 80 && m.DpiStages.Count == 3 &&
                    m.DpiStages[2].IsActive && m.PollingRateText == "1000 Hz");
        }
    }
}
#endif
