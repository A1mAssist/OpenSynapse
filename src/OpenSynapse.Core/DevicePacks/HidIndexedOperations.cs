using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Resolve a feature just before the command which uses it. Indices never survive a replay.
internal static class HidIndexedOperations
{
    private readonly record struct Operation(ushort Feature, byte Function, byte Argument, byte MaxVersion);

    internal static DeclarativeHidProtocol Compile(PackJson data, PackJson json, PackCapabilities caps)
    {
        data.Object("frame", "order", "battery", CapabilityIds.CurrentDpiGet, CapabilityIds.PollingRateGet, CapabilityIds.BatteryGet);
        var wire = new HidIndexedReport(data["frame"]);
        json.Object("id", "major", "reportId", "deviceIndex", "softwareId", "operations");
        var id = json["reportId"].Byte();
        var report = id == wire.ShortId ? wire.Short : id == wire.LongId ? wire.Long : throw json["reportId"].Error("integer-range");
        var address = json["deviceIndex"].Byte();
        if (address != wire.DirectAddress && !wire.Receiver(address)) throw json["deviceIndex"].Error("device-index");
        var first = json["softwareId"].Integer(1, wire.SoftwareMax);
        if (caps.Stages is not null || caps.StageSwitch != PackStageSwitch.None) throw json.Error("capability-mismatch");
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        if ((caps.CurrentDpi is not null) != ops.Has(CapabilityIds.CurrentDpiGet) ||
            caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.PollingRate != ops.Has(CapabilityIds.PollingRateGet) ||
            caps.EncodeCurrentDpi != ops.Has(CapabilityIds.CurrentDpiSet) ||
            (caps.PollingRates.Count > 0) != ops.Has(CapabilityIds.PollingRateSet)) throw ops.Error("capability-mismatch");
        var order = data["order"].Array(1, 3).Select(item => item.Identifier()).ToArray();
        if (order.Distinct().Count() != order.Length || order.Any(key => key is not
            (CapabilityIds.CurrentDpiGet or CapabilityIds.PollingRateGet or CapabilityIds.BatteryGet)))
            throw data["order"].Error("duplicate-or-unknown");
        var selected = order.Where(ops.Has).ToArray();
        wire.CheckSequence(first, Math.Max(selected.Length * 2, caps.EncodeCurrentDpi && caps.CurrentDpi!.IndependentAxes ? 3 : 0), json["softwareId"]);
        if (selected.Length != ops.Element.EnumerateObject().Count(kv => kv.Name.EndsWith(".get", StringComparison.Ordinal)))
            throw data["order"].Error("capability-mismatch");
        var reads = new HidReportSequence[selected.Length];
        HidReportEncoding? dpiWrite = null, rateWrite = null;
        for (var i = 0; i < selected.Length; i++)
        {
            var (op, rule) = Get(ops, selected[i]);
            var software = first + 2 * i;
            switch (selected[i])
            {
                case CapabilityIds.CurrentDpiGet:
                    reads[i] = Dpi(op, rule, software, caps.CurrentDpi!);
                    break;
                case CapabilityIds.PollingRateGet:
                    reads[i] = Rate(op, rule, software);
                    break;
                case CapabilityIds.BatteryGet:
                    var decoder = new Battery(rule, data["battery"], wire);
                    reads[i] = Query(op, software, (state, frame) =>
                        state.Mouse = decoder.Decode(state.Mouse, frame, caps.BatteryUnit));
                    break;
            }
        }
        return new(HidReportSequence.Join(reads))
        {
            DpiEncoding = dpiWrite is null ? null : dpiWrite.Encode, DpiRange = caps.CurrentDpi, PollingEncoding = rateWrite,
            Address = (wire.Address, candidate => address == wire.DirectAddress ? candidate == address : wire.Receiver(candidate)),
        };

        HidReportSequence Resolve(Operation op, int software) => wire.Resolve(report, address, software, op.Feature, op.MaxVersion);
        HidReportSequence Query(Operation op, int software, Action<HidReportState, byte[]> decode)
        {
            var bytes = wire.Encode(report, address, 0, op.Function, software + 1, 0);
            bytes[wire.Argument] = op.Argument;
            var request = new HidReportRequest(bytes, [(wire.Index, wire.ResolvedIndex)], null, false);
            return HidReportSequence.Join(Resolve(op, software), HidReportSequence.Single(wire.Query(request), decode));
        }

        HidReportSequence Dpi(Operation dpi, PackJson layout, int software, PackDpiLimits limits)
        {
            var fields = DpiFields.Parse(layout, wire);
            var maxLod = fields.Extended ? layout["maxLod"].Byte() : 0;
            if (limits.IndependentAxes != fields.Extended) throw ops.Error("dpi-axes");
            var read = Query(dpi, software, Decode);
            void Decode(HidReportState state, byte[] frame)
            {
                if (frame[wire.Argument] != dpi.Argument) throw new InvalidDataException(wire.Error("sensor"));
                if (fields.Extended && (frame.Length != wire.Long.Length || frame[fields.Lod] > maxLod))
                    throw new InvalidDataException(wire.Error("extended-dpi"));
                var x = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(fields.X));
                var y = fields.Extended ? BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(fields.Y)) : x;
                if (!limits.Accepts(x, y)) throw new InvalidDataException(wire.Error("dpi"));
                state.Mouse = state.Mouse with { CurrentDpi = (x, y) };
            }
            if (!caps.EncodeCurrentDpi) return read;
            var output = DpiFields.Parse(layout["set"].Object("type", "function", "offset", "y", "lod"), wire);
            if (fields.Extended != output.Extended) throw ops.Error("dpi-axes");
            var set = Set(ops[CapabilityIds.CurrentDpiSet], layout["set"]);
            // Extended commands preserve the validated lift-off field and the index echoed in the same reply.
            var bytes = wire.Encode(output.Extended ? wire.Long : report, address, 0, set, first + (output.Extended ? 2 : 1), 0);
            bytes[wire.Argument] = dpi.Argument;
            HidReportRequest request = output.Extended
                ? new(bytes, [(wire.Index, wire.Index), (output.Lod, fields.Lod)], output.X, true, secondInput: output.Y)
                : new(bytes, [(wire.Index, wire.ResolvedIndex)], output.X, true);
            dpiWrite = new(output.Extended ? Query(dpi, first, Decode) : Resolve(dpi, first), [request], null);
            return read;
        }

        HidReportSequence Rate(Operation query, PackJson rate, int software)
        {
            var rates = HidByteLookup.Parse(rate["rates"], wire.Short.Length, 1, 8000);
            var read = Query(query, software, (state, frame) => state.Mouse = state.Mouse with
            {
                PollingRate = rates.Read(frame) ?? throw new InvalidDataException(wire.Error("rate")),
            });
            if (caps.PollingRates.Count == 0) return read;
            var set = rate["set"].Object("type", "function", "offset");
            var offset = set["offset"].Integer(wire.Argument, wire.Short.Length - 1);
            var function = Set(ops[CapabilityIds.PollingRateSet], set);
            if (caps.PollingRates.Except(rates.Entries.Select(entry => entry.Value)).Any())
                throw ops[CapabilityIds.PollingRateSet].Error("unsupported-rate");
            var bytes = wire.Encode(report, address, 0, function, first + 1, 0);
            rateWrite = new(Resolve(query, first), [new(bytes, [(wire.Index, wire.ResolvedIndex)], offset, false)],
                caps.PollingRates.ToDictionary(hz => hz, rates.Encode));
            return read;
        }

        byte Set(PackJson op, PackJson rule)
        {
            op.Object("function", "type")["type"].Require(rule["type"].Text());
            var function = wire.Function(rule["function"]);
            Match(op["function"], function);
            return function;
        }

        (Operation Query, PackJson Layout) Get(PackJson ops, string capability)
        {
            var op = ops[capability].Object("request", "response");
            var request = op["request"].Object("feature", "function", "argument");
            var feature = request["feature"].HexId();
            var level = capability == CapabilityIds.BatteryGet && caps.BatteryUnit == PackBatteryUnit.Level;
            foreach (var rule in data[capability].Array(1, 32))
            {
                rule.Object("feature", "version", "function", "argument", "receiverArgument", "type", "offset", "set", "rates",
                    "y", "lod", "maxLod", "status", "levelType", "flags", "flagOffset", "unknownWhenCharging", "fullStatus");
                if (rule["feature"].HexId() != feature || level && !rule.Has("levelType")) continue;
                var function = wire.Function(rule["function"]);
                var argument = rule[wire.Receiver(address) && rule.Has("receiverArgument") ? "receiverArgument" : "argument"].Byte();
                var response = op["response"];
                if (rule.Has("y"))
                {
                    response.Object("type", "offset", "y", "lod");
                    Match(response["y"], rule["y"].Byte());
                    Match(response["lod"], rule["lod"].Byte());
                }
                else if (capability == CapabilityIds.BatteryGet)
                    Match(response.Object("type", "offset", "status")["status"], rule["status"].Byte());
                else response.Object("type", "offset");
                response["type"].Require(rule[level ? "levelType" : "type"].Text());
                Match(request["function"], function);
                Match(request["argument"], argument);
                var value = rule.Has("rates") ? rule["rates"] : rule;
                Match(response["offset"], value["offset"].Integer(wire.Argument, wire.Long.Length - 1));
                return (new(feature, function, argument, rule["version"].Byte()), rule);
            }
            throw request["feature"].Error("unsupported-feature");
        }
    }

    private static void Match(PackJson field, int expected) => field.Integer(expected, expected);

    private readonly record struct DpiFields(int X, int Y, int Lod)
    {
        internal bool Extended => Y != 0;

        internal static DpiFields Parse(PackJson rule, HidIndexedReport wire)
        {
            var extended = rule.Has("y");
            var length = extended ? wire.Long.Length : wire.Short.Length;
            var x = rule["offset"].Integer(wire.Argument + 1, length - 2);
            if (!extended) return new(x, 0, 0);
            var y = rule["y"].Integer(x + 2, length - 2);
            return new(x, y, rule["lod"].Integer(y + 2, length - 1));
        }
    }

    private sealed class Battery
    {
        private readonly int _critical, _low, _high, _maxStatus;
        private readonly int[] _charging;
        private readonly string _error;
        private readonly int _value, _status, _flag;
        private readonly byte[]? _flags;
        private readonly byte? _unknown, _full;
        internal Battery(PackJson rule, PackJson rules, HidIndexedReport wire)
        {
            rules.Object("maxStatus", "charging", "criticalMax", "lowMax", "highMax");
            _error = wire.Error("battery");
            _maxStatus = rules["maxStatus"].Byte();
            _charging = rules["charging"].Array(1, _maxStatus + 1).Select(x => x.Integer(0, _maxStatus)).ToArray();
            _critical = rules["criticalMax"].Integer(0, 97);
            _low = rules["lowMax"].Integer(_critical + 1, 98);
            _high = rules["highMax"].Integer(_low + 1, 99);
            _value = rule["offset"].Integer(wire.Argument, wire.Short.Length - 1);
            _status = rule["status"].Integer(_value + 1, wire.Short.Length - 1);
            if (rule.Has("flags"))
            {
                _flag = rule["flagOffset"].Integer(_value + 1, _status - 1);
                _flags = rule["flags"].Array(1, 16).Select(x => x.Byte()).ToArray();
            }
            if (rule.Has("unknownWhenCharging")) _unknown = rule["unknownWhenCharging"].Byte();
            if (rule.Has("fullStatus")) _full = (byte)rule["fullStatus"].Integer(0, _maxStatus);
        }

        internal PackMouseState Decode(PackMouseState state, byte[] power, PackBatteryUnit unit)
        {
            var value = power[_value];
            var status = power[_status];
            if (status > _maxStatus || value > 100 || _flags is not null && !_flags.Contains(power[_flag]))
                throw new InvalidDataException(_error);
            var charging = _charging.Contains(status);
            if (charging && value == _unknown) return state with { Charging = true };
            if (status == _full) value = 100;
            if (unit == PackBatteryUnit.Percent) return state with { BatteryPercent = value, Charging = charging };
            var level = value <= _critical ? PackChargeLevel.Critical : value <= _low ? PackChargeLevel.Low :
                value <= _high ? PackChargeLevel.High : PackChargeLevel.Full;
            return state with { ChargeLevel = level, Charging = charging };
        }
    }
}
