using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Bounded page headers, optional probe, profile recheck and an optional write latch.
internal static class HidStagePages
{
    internal static DeclarativeHidProtocol Compile(PackJson definition, PackJson json, PackCapabilities caps, string? variant)
    {
        definition.Object(variant is null ? "layout" : "layouts", "headers", "read", "write", "commit", "rates", "rateMasks",
            "powerUnit", "probe", "errors");
        var layout = (variant is null ? definition["layout"] : definition["layouts"][variant])
            .Object("type", "reports", "minCount", "maxCount", "maxSlots", "sharedRate", "independentAxes");
        var xy = layout["type"].Text() switch
        {
            "u16le-xy" => true, "u16le" => false, _ => throw layout["type"].Error("unsupported-value"),
        };
        var minCount = layout["minCount"].Integer(1, 16);
        var maxCount = layout["maxCount"].Integer(minCount, 16);
        var sharedRate = layout["sharedRate"].Boolean();
        var length = json["length"].Integer(4, 65);
        var headers = definition["headers"].Object("command", "page", "read", "battery", "write", "commit");
        var readSize = headers["read"].Integer(3, length - 1);
        var batterySize = headers["battery"].Integer(3, readSize);
        var commandOffset = headers["command"].Integer(1, batterySize - 1);
        var pageOffset = headers["page"].Integer(1, batterySize - 1);
        if (pageOffset == commandOffset) throw headers.Error("overlap");
        var errors = definition.Has("errors") ? definition["errors"].Identifier() : "response";
        var probeField = definition.Has("probe") ? definition["probe"]["parameter"].Identifier() : null;
        if (probeField is null) json.Object("id", "major", "length", "reportId", "operations", "commit");
        else json.Object("id", "major", "length", "reportId", "operations", "commit", probeField);
        var rateCodes = definition["rates"].Array(1, 16).Select(v => v.Integer(1, 8000)).ToArray();
        if (rateCodes.Distinct().Count() != rateCodes.Length) throw definition["rates"].Error("duplicate");
        var reportId = json.Has("reportId") ? json["reportId"].Byte() : (byte)0;
        if (!layout["reports"].Array(1, 16).Any(item => item.Array(2, 2) is [var report, var size] &&
            report.Byte() == reportId && size.Byte() == length)) throw json.Error("report-id");
        if (caps is not { BatteryUnit: PackBatteryUnit.Percent or PackBatteryUnit.None, CurrentDpi: null, PollingRate: true,
            StageSwitch: PackStageSwitch.DedicatedCommand or PackStageSwitch.None,
            Stages: { } range } || range.MinCount < minCount || range.MaxCount > maxCount ||
            range.IndependentAxes && (!xy || !layout.Has("independentAxes") || !layout["independentAxes"].Boolean()))
            throw json.Error("capability-mismatch");
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.DpiStagesGet,
            CapabilityIds.PollingRateGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.CanSwitchStage != ops.Has(CapabilityIds.DpiStagesSet))
            throw ops.Error("capability-mismatch");

        int Offset(PackJson field) => field.Integer(readSize, length - 1);
        byte[] Header(PackJson request, int size, byte command)
        {
            var bytes = request.Object("bytes")["bytes"].Array(size, size).Select(b => b.Byte()).ToArray();
            if (bytes[0] != reportId || bytes[commandOffset] != command) throw request.Error("report-or-command");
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
        var read = definition["read"].Byte();
        byte[]? batteryHeader = null;
        HidBatteryFields? batteryReader = null;
        if (caps.Battery)
        {
            var power = ops[CapabilityIds.BatteryGet].Object("request", "response");
            batteryHeader = Header(power["request"], batterySize, read);
            var unit = definition.Has("powerUnit") ? definition["powerUnit"].Object("field", "scale") : (PackJson?)null;
            var scaled = unit?["field"].Identifier() ?? "percent";
            var battery = power["response"].Object("percent", scaled, "charging");
            var field = battery.Has("percent") ? "percent" : scaled;
            if (scaled != "percent" && battery.Has(scaled) == battery.Has("percent")) throw battery.Error("battery-unit");
            var percent = Offset(battery[field]);
            var charging = Offset(battery["charging"]);
            if (charging == percent) throw battery.Error("overlap");
            batteryReader = new(Query(batteryHeader), percent, new(charging, 255, 0), 0,
                field != "percent" ? unit!.Value["scale"].Integer(1, 100) : 1);
        }

        var pages = new List<byte[]>();
        int Page(byte[] header)
        {
            if (header[pageOffset] == batteryHeader?[pageOffset] || pages.Any(page => page.SequenceEqual(header)))
                throw ops.Error("ambiguous-headers");
            pages.Add(header);
            return pages.Count - 1;
        }
        var table = ops[CapabilityIds.DpiStagesGet].Object("profile", "colors", "request", "response");
        var profile = table["profile"].Object("request", "response");
        var status = profile["response"].Object("slot", "slots", "active", "activeBase", "count");
        var activeBase = status.Has("activeBase") ? status["activeBase"].Integer(0, 1) : 1;
        var fields = new HidDenseDpiTable.ProfileField(Page(Header(profile["request"], readSize, read)), Offset(status["slot"]),
            status["slots"].Integer(1, layout["maxSlots"].Integer(1, 256)), Offset(status["active"]), activeBase,
            range.MinCount == range.MaxCount && !status.Has("count") ? null : Offset(status["count"]));
        if (fields.Slot == fields.Active || fields.Slot == fields.Count || fields.Active == fields.Count) throw status.Error("overlap");
        var rows = table["response"].Object("type", "offset", "scale", "bias");
        rows["type"].Require(layout["type"].Text());
        var rowBytes = (xy ? 4 : 2) * range.MaxCount;
        var offset = rows["offset"].Integer(readSize, length - rowBytes);
        var rowStep = Page(Header(table["request"], readSize, read));
        var data = new HidDenseDpiTable.RowsField(new(rowStep, offset), xy ? 2 : 1,
            rows["scale"].Integer(1, 100), rows["bias"].Integer(0, 1));
        if (range.StepDpi % data.Scale != 0 || range.MinDpi % data.Scale != 0) throw rows.Error("dpi-scale");
        HidDenseDpiTable.PageField? rgb = null;
        if (table.Has("colors"))
        {
            var colors = table["colors"].Object("request", "response");
            var color = colors["response"].Object("offset", "type");
            color["type"].Require("rgb8");
            rgb = new(Page(Header(colors["request"], readSize, read)), color["offset"].Integer(readSize, length - 3 * range.MaxCount));
        }

        var polling = ops[CapabilityIds.PollingRateGet].Object("request", "response");
        var header = Header(polling["request"], readSize, read);
        var rate = polling["response"].Object("offset", "mask", "values");
        var rateOffset = Offset(rate["offset"]);
        var mask = rate["mask"].Byte();
        if (!definition["rateMasks"].Array(1, 8).Any(m => m.Byte() == mask)) throw rate["mask"].Error("polling-mask");
        if (sharedRate && (!pages[rowStep].SequenceEqual(header) || rateOffset >= offset && rateOffset < offset + rowBytes))
            throw rate.Error("scalar-page");
        var rates = rate["values"].Array(1, rateCodes.Length).Select(v => v.Integer(1, 8000)).ToArray();
        if (caps.PollingRates.Count > 0 && !rates.SequenceEqual(caps.PollingRates) || !rates.SequenceEqual(rateCodes.Intersect(rates)))
            throw rate.Error("polling-values");
        var lookup = new HidByteLookup(HidByteField.Parse(rate, length), rates.ToDictionary(hz => Array.IndexOf(rateCodes, hz)));
        if (rates.Any(hz => (Array.IndexOf(rateCodes, hz) << System.Numerics.BitOperations.TrailingZeroCount((uint)mask)) > mask))
            throw rate.Error("polling-mask");
        var rateStep = sharedRate ? rowStep : Page(header);
        pages.Add(pages[fields.Step]);
        var stages = new HidDenseDpiTable(new([.. pages.Select(h => new HidReportSequence.Step(Query(h), [], []))]),
            range, fields, data, rgb, pages.Count - 1, new(rateStep, lookup));

        HidReportSequence? probe = null;

        if (probeField is not null && json.Has(probeField))
        {
            var check = definition["probe"].Object("parameter", "bytes", "offset", "value", "requireAllRates");
            var expected = check["bytes"].Array(commandOffset + 1, readSize).Select(b => b.Byte()).ToArray();
            var request = Header(json[probeField], expected.Length, expected[commandOffset]);
            if (!request.SequenceEqual(expected) || check["requireAllRates"].Boolean() && !rates.SequenceEqual(rateCodes))
                throw json.Error(probeField + "-layout");
            var at = Offset(check["offset"]);
            var value = check["value"].Byte();
            probe = HidReportSequence.Single(Query(request), (_, frame) =>
            {
                if (frame[at] != value) throw new InvalidDataException(errors + "." + probeField);
            });
        }
        byte[] Set(PackJson op, string field)
        {
            op.Object("request", "field")["field"].Require(field);
            return Header(op["request"], headers["write"].Integer(commandOffset + 1, length - 1), definition["write"].Byte());
        }
        var writable = caps.CanSwitchStage || caps.PollingRates.Count > 0;
        if (ops.Has(CapabilityIds.PollingRateSet) != (caps.PollingRates.Count > 0) ||
            json.Has("commit") != (writable && definition.Has("commit"))) throw json.Error("capability-mismatch");
        HidReportRequest[] latch = json.Has("commit")
            ? [Frame(Header(json["commit"], headers["commit"].Integer(commandOffset + 1, length), definition["commit"].Byte()))] : [];
        var setRate = caps.PollingRates.Count > 0 ? Set(ops[CapabilityIds.PollingRateSet], "rateIndex") : null;
        HidReportEncoding? selection = null;
        if (caps.CanSwitchStage)
        {
            var select = Set(ops[CapabilityIds.DpiStagesSet], activeBase == 0 ? "stage0" : "stage1");
            if (setRate is not null && select.SequenceEqual(setRate)) throw ops.Error("ambiguous-headers");
            selection = new(null, [Frame(select, input: true), .. latch], null);
        }
        return new(HidReportSequence.Join(probe, batteryReader?.Read, stages.Compile()))
        {
            Stages = stages, StageRange = range, StageEncoding = selection, ResponseError = MapError,
            PollingEncoding = setRate is null ? null : new(null, [Frame(setRate, input: true), .. latch], rates.ToDictionary(hz => hz, lookup.Encode)),
        };

        string MapError(string error)
        {
            if (!error.StartsWith("response.", StringComparison.Ordinal)) return error;
            var reason = error[9..];
            if (reason.StartsWith("equals[", StringComparison.Ordinal)) reason = "header";
            return errors + "." + (reason switch
            {
                "percent" or "charging" => "battery", "hz" => "rate", _ => reason,
            });
        }
    }
}
