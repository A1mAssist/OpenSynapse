using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>Compiles legacy ASUS pages into the same report, battery and DPI layouts as hid-report-v1.</summary>
public sealed class AsusRogProtocol : DeclarativeHidProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("rog-mouse").Object("layouts", "read", "write",
        "commit", "rates", "rateMasks", "quarterScale", "booster");
    private static readonly int[] RateCodes = Data["rates"].Array(1, 16).Select(v => v.Integer(1, 8000)).ToArray();

    internal static AsusRogProtocol Parse(PackJson json, string id, PackCapabilities caps) => new(json, id, caps);

    private AsusRogProtocol(PackJson json, string id, PackCapabilities caps)
    {
        json.Object("id", "major", "length", "reportId", "operations", "commit", "booster");
        var layout = Data["layouts"][id].Object("type", "reports");
        var xy = layout["type"].Text() == "u16le-xy";
        var length = json["length"].Integer(64, 65);
        var reportId = json.Has("reportId") ? json["reportId"].Byte() : (byte)0;
        if (!layout["reports"].Array(1, 16).Any(item => item.Array(2, 2) is [var report, var size] &&
            report.Byte() == reportId && size.Byte() == length)) throw json.Error("report-id");
        if (caps is not { BatteryUnit: PackBatteryUnit.Percent or PackBatteryUnit.None, CurrentDpi: null, PollingRate: true,
            StageSwitch: PackStageSwitch.DedicatedCommand or PackStageSwitch.None,
            Stages: { MinCount: >= 2, MaxCount: <= 4, IndependentAxes: false } range })
            throw json.Error("rog-capabilities");
        StageRange = range;
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.DpiStagesGet,
            CapabilityIds.PollingRateGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.CanSwitchStage != ops.Has(CapabilityIds.DpiStagesSet))
            throw ops.Error("capability-mismatch");

        int Offset(PackJson field) => field.Integer(4, length - 1);
        byte[] Header(PackJson request, int size, byte command)
        {
            var bytes = request.Object("bytes")["bytes"].Array(size, size).Select(b => b.Byte()).ToArray();
            if (bytes[0] != reportId || bytes[1] != command) throw request.Error("report-or-command");
            return bytes;
        }
        HidReportRequest Frame(byte[] header, bool input = false)
        {
            var template = new byte[length];
            header.CopyTo(template, 0);
            return new(template, null, input ? header.Length : null, false);
        }
        HidReportExchange Query(byte[] header) => new(Frame(header), length,
            Enumerable.Range(0, header.Length).ToDictionary(i => i, i => header[i]), null, null, null);
        var read = Data["read"].Byte();
        byte[]? batteryHeader = null;
        OfflineBatteryProtocol? batteryReader = null;
        if (caps.Battery)
        {
            var power = ops[CapabilityIds.BatteryGet].Object("request", "response");
            batteryHeader = Header(power["request"], 3, read);
            var battery = power["response"].Object("percent", "quarters", "charging");
            var quarters = battery.Has("quarters");
            if (quarters == battery.Has("percent")) throw battery.Error("battery-unit");
            var percent = Offset(battery[quarters ? "quarters" : "percent"]);
            var charging = Offset(battery["charging"]);
            if (charging == percent) throw battery.Error("overlap");
            batteryReader = new(Query(batteryHeader), percent, new(charging, 255, 0), 0,
                quarters ? Data["quarterScale"].Integer(1, 100) : 1);
        }

        var pages = new List<byte[]>();
        int Page(byte[] header)
        {
            if (header[2] == batteryHeader?[2] || pages.Any(page => page.SequenceEqual(header)))
                throw ops.Error("ambiguous-headers");
            pages.Add(header);
            return pages.Count - 1;
        }
        var table = ops[CapabilityIds.DpiStagesGet].Object("profile", "colors", "request", "response");
        var profile = table["profile"].Object("request", "response");
        var status = profile["response"].Object("slot", "slots", "active", "activeBase", "count");
        var activeBase = status.Has("activeBase") ? status["activeBase"].Integer(0, 1) : 1;
        var fields = new HidDenseDpiTable.ProfileField(Page(Header(profile["request"], 4, read)), Offset(status["slot"]),
            status["slots"].Integer(1, 5), Offset(status["active"]), activeBase,
            range.MinCount == range.MaxCount && !status.Has("count") ? null : Offset(status["count"]));
        if (fields.Slot == fields.Active || fields.Slot == fields.Count || fields.Active == fields.Count) throw status.Error("overlap");
        var rows = table["response"].Object("type", "offset", "scale", "bias");
        rows["type"].Require(layout["type"].Text());
        var rowBytes = (xy ? 4 : 2) * range.MaxCount;
        var offset = rows["offset"].Integer(4, length - rowBytes);
        var rowStep = Page(Header(table["request"], 4, read));
        var data = new HidDenseDpiTable.RowsField(new(rowStep, offset), xy ? 2 : 1,
            rows["scale"].Integer(1, 100), rows["bias"].Integer(0, 1));
        if (range.StepDpi % data.Scale != 0 || range.MinDpi % data.Scale != 0) throw rows.Error("dpi-scale");
        HidDenseDpiTable.PageField? rgb = null;
        if (table.Has("colors"))
        {
            var colors = table["colors"].Object("request", "response");
            var color = colors["response"].Object("offset", "type");
            color["type"].Require("rgb8");
            rgb = new(Page(Header(colors["request"], 4, read)), color["offset"].Integer(4, length - 3 * range.MaxCount));
        }

        var polling = ops[CapabilityIds.PollingRateGet].Object("request", "response");
        var header = Header(polling["request"], 4, read);
        var rate = polling["response"].Object("offset", "mask", "values");
        var rateOffset = Offset(rate["offset"]);
        var mask = rate["mask"].Byte();
        if (!Data["rateMasks"].Array(1, 8).Any(m => m.Byte() == mask)) throw rate["mask"].Error("polling-mask");
        // Scalar devices place the non-overlapping rate and stages on a single page.
        if (!xy && (!pages[rowStep].SequenceEqual(header) || rateOffset >= offset && rateOffset < offset + rowBytes))
            throw rate.Error("scalar-page");
        var rates = rate["values"].Array(1, RateCodes.Length).Select(v => v.Integer(125, 8000)).ToArray();
        if (!rates.SequenceEqual(caps.PollingRates) || !rates.SequenceEqual(RateCodes.Intersect(rates)))
            throw rate.Error("polling-values");
        var lookup = new HidByteLookup(HidByteField.Parse(rate, length), rates.ToDictionary(hz => Array.IndexOf(RateCodes, hz)));
        var rateStep = xy ? Page(header) : rowStep;
        pages.Add(pages[fields.Step]);
        Stages = new(new([.. pages.Select(h => new HidReportSequence.Step(Query(h), [], []))]),
            range, fields, data, rgb, pages.Count - 1, new(rateStep, lookup));

        HidReportSequence? probe = null;

        if (json.Has("booster"))
        {
            var booster = Data["booster"].Object("bytes", "offset", "value");
            var expected = booster["bytes"].Array(4, 4).Select(b => b.Byte()).ToArray();
            var request = Header(json["booster"], expected.Length, expected[1]);
            if (!request.SequenceEqual(expected) || !rates.SequenceEqual(RateCodes)) throw json.Error("booster-layout");
            var at = Offset(booster["offset"]);
            var value = booster["value"].Byte();
            probe = HidReportSequence.Single(Query(request), (_, frame) =>
            {
                if (frame[at] != value) throw new InvalidDataException("rog.booster");
            });
        }
        byte[] Set(PackJson op, string field)
        {
            op.Object("request", "field")["field"].Require(field);
            return Header(op["request"], 5, Data["write"].Byte());
        }
        var setRate = Set(ops[CapabilityIds.PollingRateSet], "rateIndex");
        var commit = Frame(Header(json["commit"], 3, Data["commit"].Byte()));
        if (caps.CanSwitchStage)
        {
            var select = Set(ops[CapabilityIds.DpiStagesSet], activeBase == 0 ? "stage0" : "stage1");
            if (select.SequenceEqual(setRate)) throw ops.Error("ambiguous-headers");
            StageEncoding = new(null, [Frame(select, input: true), commit], null);
        }
        PollingEncoding = new(null, [Frame(setRate, input: true), commit], rates.ToDictionary(hz => hz, lookup.Encode));
        Read = HidReportSequence.Join(probe, batteryReader?.Read, Stages.Compile());
        ResponseError = error =>
        {
            if (!error.StartsWith("response.", StringComparison.Ordinal)) return error;
            var reason = error[9..];
            if (reason.StartsWith("equals[", StringComparison.Ordinal)) reason = "header";
            return "rog." + (reason switch
            {
                "percent" or "charging" => "battery", "hz" => "rate", _ => reason,
            });
        };
    }

    // Compatibility API: both frames are generated by the same offline encoding as fixtures.
    public (byte[] Change, byte[] Commit) EncodeSelection(PackStageTable baseline, byte stage)
    {
        var frames = EncodeStage(baseline, stage, NoQuery);
        return (frames[0], frames[1]);
    }

    public (byte[] Change, byte[] Commit) EncodePolling(int hz)
    {
        var frames = EncodePolling(NoQuery, hz);
        return (frames[0], frames[1]);
    }

    private static byte[] NoQuery(byte[] _) => throw new InvalidOperationException("Unexpected preparation query");
}
