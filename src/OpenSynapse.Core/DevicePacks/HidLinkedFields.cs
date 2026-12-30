namespace OpenSynapse.Core.DevicePacks;

internal static class HidLinkedFields
{
    private sealed record Link(string Name, HidByteField Rate, HidByteField Active, int WriteOffset);

    internal static DeclarativeHidProtocol Compile(PackJson data, PackJson spec, PackCapabilities caps)
    {
        spec.Object("id", "major", "link", "rates", "config", "battery");
        data.Object("commandOffset", "invertFrom", "headerError", "battery", "config", "rates", "rateBase", "activeBase",
            "links", "setRate", "stages", "errors");
        var errors = data.Has("errors") ? data["errors"].Identifier() : "response";
        var command = data["commandOffset"].Integer(1, 64);
        var headerError = data["headerError"].Identifier();
        int? invertFrom = data.Has("invertFrom") ? data["invertFrom"].Integer(1, command) : null;
        var battery = data["battery"].Object("request", "responseId", "identity", "percentOffset", "chargingOffset");
        var power = Report(battery, spec["battery"]);
        var config = Report(data["config"].Object("request", "responseId"), spec["config"]);
        var setRate = data.Has("setRate") ? HidReportRequest.Parse(data["setRate"], 65, null, null) : null;
        var percent = battery["percentOffset"].Integer(command + 1, power.Length - 1);
        var charging = battery["chargingOffset"].Integer(command + 1, power.Length - 1);
        if (percent == charging) throw battery.Error("overlap");
        (int Offset, byte[] Bytes, string Error)? check = null;
        if (battery.Has("identity"))
        {
            var identity = battery["identity"].Object("offset", "bytes", "error");
            var bytes = identity["bytes"].Array(1, power.Length).Select(value => value.Byte()).ToArray();
            var offset = identity["offset"].Integer(command + 1, power.Length - bytes.Length);
            if (Enumerable.Range(offset, bytes.Length).Any(i => i == percent || i == charging)) throw identity.Error("overlap");
            check = (offset, bytes, identity["error"].Identifier());
        }

        var rates = data["rates"].Array(1, 16).Select(v => v.Integer(1, 8000)).ToArray();
        if (rates.Distinct().Count() != rates.Length) throw data["rates"].Error("duplicate");
        var rateBase = data["rateBase"].Integer(0, 256 - rates.Length);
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
            !caps.PollingRates.SequenceEqual(setRate is null ? Array.Empty<int>() : rates)) throw spec.Error(errors + "-capabilities");
        if (!spec["rates"].Array(rates.Length, rates.Length).Select(v => v.Integer(1, 8000)).SequenceEqual(rates))
            throw spec.Error(errors + "-layout");

        var occupied = new byte[config.Length];
        void Reserve(int index, int mask)
        {
            if ((occupied[index] & mask) != 0) throw data.Error("overlap");
            occupied[index] |= (byte)mask;
        }
        for (int i = 0; i <= command; i++) Reserve(i, 255);
        Reserve(count, 255);
        for (int i = 0; i < sizeof(ushort) * maxCount; i++)
        {
            Reserve(x + i, 255);
            if (y.HasValue) Reserve(y.Value + i, 255);
        }
        var links = data["links"].Array(1, 16).Select(link =>
        {
            link.Object("name", "rate", "active", "writeOffset");
            var rate = HidByteField.Parse(link["rate"].Object("offset", "mask"), config.Length);
            var active = HidByteField.Parse(link["active"].Object("offset", "mask"), config.Length);
            Reserve(rate.Offset, rate.Mask);
            Reserve(active.Offset, active.Mask);
            if (rate.Mask >> rate.Shift < rateBase + rates.Length - 1 || active.Mask >> active.Shift < activeBase + maxCount - 1)
                throw link.Error("field-capacity");
            return new Link(link["name"].Text(), rate, active,
                setRate is null ? -1 : link["writeOffset"].Integer(command + 1, setRate.Length - 1));
        }).ToArray();
        if (links.DistinctBy(link => link.Name).Count() != links.Length) throw data["links"].Error("duplicate");
        if (setRate is not null && links.DistinctBy(link => link.WriteOffset).Count() != links.Length)
            throw data["links"].Error("overlap");
        var selected = spec["link"].Text();
        var link = links.SingleOrDefault(link => link.Name == selected) ?? throw spec.Error(errors + "-link");

        var axes = new HidDenseDpiTable.AxisLayout(x, y, 2, ZeroYUsesX: zeroYUsesX);
        var lookup = new HidByteLookup(link.Rate, rates.Select((value, i) => (value, code: i + rateBase))
            .ToDictionary(pair => pair.code, pair => pair.value));
        var read = HidReportSequence.Join(HidReportSequence.Single(power, (state, frame) =>
        {
            if (check is { } identity && !frame.AsSpan(identity.Offset).StartsWith(identity.Bytes))
                throw new InvalidDataException(identity.Error);
            if (frame[percent] > 100 || frame[charging] > 1) throw new InvalidDataException(errors + ".power");
            state.Mouse = state.Mouse with { BatteryPercent = frame[percent], Charging = frame[charging] == 1 };
        }), HidReportSequence.Single(config, (state, frame) =>
        {
            var size = frame[count];
            var active = link.Active.Read(frame) + 1 - activeBase;
            if (lookup.Read(frame) is not int hz || size < minCount || size > maxCount || active < 1 || active > size)
                throw new InvalidDataException(errors + ".config");
            state.Mouse = state.Mouse with { Stages = axes.Read(frame, size, active, limits, errors + ".dpi"), PollingRate = hz };
        }));
        if (setRate is null) return new(read);

        // The write replaces every link. Preserve only validated sibling codes from this very snapshot.
        var others = links.Where(item => item != link).Select(item => (item.WriteOffset, item.Rate)).ToArray();
        var prepare = read.OnResult((_, frame) =>
        {
            foreach (var (_, field) in others)
            {
                var code = field.Read(frame) - rateBase;
                if (code < 0 || code >= rates.Length) throw new InvalidDataException(errors + ".other-rate");
            }
        });
        var output = new HidReportRequest(setRate.Encode(), null, link.WriteOffset, false, invertFrom, others);
        var codes = rates.ToDictionary(hz => hz, hz => (byte)(Array.IndexOf(rates, hz) + rateBase));
        return new(read) { PollingEncoding = new(prepare, [output], codes) };

        HidReportExchange Report(PackJson operation, PackJson expected)
        {
            var template = HidReportRequest.Parse(operation["request"], 65, null, null).Encode();
            if (command >= template.Length) throw operation.Error("command-offset");
            if (expected.Byte() != template[command]) throw spec.Error(errors + "-layout");
            var header = new Dictionary<int, byte> { [0] = operation["responseId"].Byte(), [command] = template[command] };
            return new(new(template, null, null, false, invertFrom), template.Length, header, null, null, null, headerError: headerError);
        }
    }
}
