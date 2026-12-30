namespace OpenSynapse.Core.DevicePacks;

internal static class MchoseMouseProtocol
{
    private static readonly PackJson Layouts = TrustedHidData.Load("mchose-mouse");
    private sealed record Link(string Name, HidByteField Rate, HidByteField Active, int WriteOffset);

    internal static DeclarativeHidProtocol Parse(PackJson spec, PackCapabilities caps, string layout)
    {
        spec.Object("id", "major", "link", "rates", "config", "battery");
        var data = Layouts[layout];
        data.Object("commandOffset", "invertFrom", "headerError", "battery", "config", "rates", "rateBase", "activeBase",
            "links", "setRate", "stages");
        var command = data["commandOffset"].Integer(1, 64);
        var headerError = data["headerError"].Text();
        int? invertFrom = data.Has("invertFrom") ? data["invertFrom"].Integer(1, command) : null;
        var battery = data["battery"].Object("request", "responseId", "identity", "percentOffset", "chargingOffset");
        var power = Report(battery, spec["battery"]);
        var config = Report(data["config"].Object("request", "responseId"), spec["config"]);
        var setRate = data.Has("setRate") ? HidReportRequest.Parse(data["setRate"], 65, null, null) : null;
        var percent = battery["percentOffset"].Integer(command + 1, power.Length - 1);
        var charging = battery["chargingOffset"].Integer(command + 1, power.Length - 1);
        (int Offset, byte[] Bytes, string Error)? check = null;
        if (battery.Has("identity"))
        {
            var identity = battery["identity"].Object("offset", "bytes", "error");
            var bytes = identity["bytes"].Array(1, power.Length).Select(value => value.Byte()).ToArray();
            check = (identity["offset"].Integer(command + 1, power.Length - bytes.Length), bytes, identity["error"].Text());
        }

        var rates = data["rates"].Array(1, 16).Select(v => v.Integer(125, 8000)).ToArray();
        var rateBase = data["rateBase"].Integer(0, 1);
        var activeBase = data["activeBase"].Integer(0, 1);
        var stages = data["stages"].Object("countOffset", "minCount", "maxCount", "type", "xOffset", "yOffset",
            "zeroYUsesX", "minDpi", "maxDpi", "stepDpi");
        stages["type"].Require("u16le");
        var minCount = stages["minCount"].Integer(1, 16);
        var maxCount = stages["maxCount"].Integer(minCount, 16);
        var minDpi = stages["minDpi"].Integer(1, ushort.MaxValue);
        var limits = new PackDpiRange(minCount, maxCount, minDpi, stages["maxDpi"].Integer(minDpi, ushort.MaxValue),
            stages["stepDpi"].Integer(1, ushort.MaxValue), stages.Has("yOffset"));
        var count = stages["countOffset"].Integer(command + 1, config.Length - 1);
        var lastAxisStart = config.Length - sizeof(ushort) * maxCount;
        var x = stages["xOffset"].Integer(command + 1, lastAxisStart);
        int? y = limits.IndependentAxes ? stages["yOffset"].Integer(command + 1, lastAxisStart) : null;
        var zeroYUsesX = stages.Has("zeroYUsesX") && stages["zeroYUsesX"].Boolean();

        if (caps.BatteryUnit != PackBatteryUnit.Percent || caps.Stages != limits || !caps.PollingRate ||
            caps.StageSwitch != PackStageSwitch.None || caps.CurrentDpi is not null ||
            !caps.PollingRates.SequenceEqual(setRate is null ? Array.Empty<int>() : rates)) throw spec.Error("mchose-capabilities");
        if (!spec["rates"].Array(rates.Length, rates.Length).Select(v => v.Integer(125, 8000)).SequenceEqual(rates))
            throw spec.Error("mchose-layout");

        var links = data["links"].Array(1, 16).Select(link =>
        {
            link.Object("name", "rate", "active", "writeOffset");
            var rate = HidByteField.Parse(link["rate"].Object("offset", "mask"), config.Length);
            var active = HidByteField.Parse(link["active"].Object("offset", "mask"), config.Length);
            if (rate.Offset == active.Offset && (rate.Mask & active.Mask) != 0) throw link.Error("overlap");
            return new Link(link["name"].Text(), rate, active,
                setRate is null ? -1 : link["writeOffset"].Integer(command + 1, setRate.Length - 1));
        }).ToArray();
        if (setRate is not null && links.DistinctBy(link => link.WriteOffset).Count() != links.Length)
            throw data["links"].Error("overlap");
        var selected = spec["link"].Text();
        var link = links.SingleOrDefault(link => link.Name == selected) ?? throw spec.Error("mchose-link");

        var axes = new HidDenseDpiTable.AxisLayout(x, y, 2, ZeroYUsesX: zeroYUsesX);
        var lookup = new HidByteLookup(link.Rate, rates.Select((value, i) => (value, code: i + rateBase))
            .ToDictionary(pair => pair.code, pair => pair.value));
        var read = HidReportSequence.Join(HidReportSequence.Single(power, (state, frame) =>
        {
            if (check is { } identity && !frame.AsSpan(identity.Offset).StartsWith(identity.Bytes))
                throw new InvalidDataException(identity.Error);
            if (frame[percent] > 100 || frame[charging] > 1) throw new InvalidDataException("mchose.power");
            state.Mouse = new(frame[percent], frame[charging] == 1);
        }), HidReportSequence.Single(config, (state, frame) =>
        {
            var size = frame[count];
            var active = link.Active.Read(frame) + 1 - activeBase;
            if (lookup.Read(frame) is not int hz || size < minCount || size > maxCount || active < 1 || active > size)
                throw new InvalidDataException("mchose.config");
            state.Mouse = state.Mouse with { Stages = axes.Read(frame, size, active, limits, "mchose.dpi"), PollingRate = hz };
        }));
        if (setRate is null) return new(read);

        // The write replaces every link. Preserve only validated sibling codes from this very snapshot.
        var others = links.Where(item => item != link).Select(item => (item.WriteOffset, item.Rate)).ToArray();
        var prepare = read.OnResult((_, frame) =>
        {
            foreach (var (_, field) in others)
            {
                var code = field.Read(frame) - rateBase;
                if (code < 0 || code >= rates.Length) throw new InvalidDataException("mchose.other-rate");
            }
        });
        var output = new HidReportRequest(setRate.Encode(), null, link.WriteOffset, false, invertFrom, others);
        var codes = rates.ToDictionary(hz => hz, hz => (byte)(Array.IndexOf(rates, hz) + rateBase));
        return new(read) { PollingEncoding = new(prepare, [output], codes) };

        HidReportExchange Report(PackJson operation, PackJson expected)
        {
            var template = HidReportRequest.Parse(operation["request"], 65, null, null).Encode();
            if (command >= template.Length) throw operation.Error("command-offset");
            if (expected.Byte() != template[command]) throw spec.Error("mchose-layout");
            var header = new Dictionary<int, byte> { [0] = operation["responseId"].Byte(), [command] = template[command] };
            return new(new(template, null, null, false, invertFrom), template.Length, header, null, null, null, headerError: headerError);
        }
    }
}
