using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>HID++ 2.0 offline reports. The example address is not an identity or a saved feature index.</summary>
public sealed class LogitechHidPlusProtocol : DeclarativeHidProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("logitech-hidpp").Object("frame", "battery",
        CapabilityIds.CurrentDpiGet, CapabilityIds.PollingRateGet, CapabilityIds.BatteryGet);
    private static readonly HidIndexedReport Wire = new(Data["frame"]);
    private readonly record struct Operation(ushort Feature, byte Function, byte Argument, byte MaxVersion);
    private readonly byte _address;
    private readonly PackBatteryUnit _unit;

    internal new static LogitechHidPlusProtocol Parse(PackJson json, PackCapabilities caps) => new(json, caps);

    private LogitechHidPlusProtocol(PackJson json, PackCapabilities caps)
    {
        json.Object("id", "major", "reportId", "deviceIndex", "softwareId", "operations");
        var id = json["reportId"].Byte();
        var report = id == Wire.ShortId ? Wire.Short : id == Wire.LongId ? Wire.Long : throw json["reportId"].Error("integer-range");
        _address = json["deviceIndex"].Byte();
        if (_address != Wire.DirectAddress && !Wire.Receiver(_address)) throw json["deviceIndex"].Error("device-index");
        var first = (byte)json["softwareId"].Integer(1, Wire.SoftwareMax); // Reserve all six transactions; zero is an event.
        _unit = caps.BatteryUnit;
        if (caps is not { CurrentDpi: { } limits, Stages: null, StageSwitch: PackStageSwitch.None })
            throw json.Error("hidpp-capabilities");
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.PollingRate != ops.Has(CapabilityIds.PollingRateGet) ||
            caps.EncodeCurrentDpi != ops.Has(CapabilityIds.CurrentDpiSet) ||
            (caps.PollingRates.Count > 0) != ops.Has(CapabilityIds.PollingRateSet)) throw ops.Error("capability-mismatch");

        var (dpi, layout) = Get(ops, CapabilityIds.CurrentDpiGet);
        var fields = DpiFields.Parse(layout);
        var output = DpiFields.Parse(layout["set"]);
        var maxLod = fields.Extended ? layout["maxLod"].Byte() : 0;
        if (limits.IndependentAxes != fields.Extended || fields.Extended != output.Extended) throw ops.Error("dpi-axes");

        HidReportSequence Resolve(Operation op, int software) => Wire.Resolve(report, _address, software, op.Feature, op.MaxVersion);
        HidReportSequence Query(Operation op, int software, Action<HidReportState, byte[]> decode)
        {
            var bytes = Wire.Encode(report, _address, 0, op.Function, software + 1, 0);
            bytes[Wire.Argument] = op.Argument;
            var request = new HidReportRequest(bytes, [(Wire.Index, Wire.ResolvedIndex)], null, false);
            return HidReportSequence.Join(Resolve(op, software), HidReportSequence.Single(Wire.Query(request), decode));
        }

        var readDpi = Query(dpi, first, (state, frame) =>
        {
            if (frame[Wire.Argument] != dpi.Argument) throw new InvalidDataException("hidpp.sensor");
            if (fields.Extended && (frame.Length != Wire.Long.Length || frame[fields.Lod] > maxLod))
                throw new InvalidDataException("hidpp.extended-dpi");
            var x = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(fields.X));
            var y = fields.Extended ? BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(fields.Y)) : x;
            if (!limits.Accepts(x, y)) throw new InvalidDataException("hidpp.dpi");
            state.Mouse = state.Mouse with { CurrentDpi = (x, y) };
        });
        if (caps.EncodeCurrentDpi)
        {
            var set = Set(ops[CapabilityIds.CurrentDpiSet], layout["set"]);
            // Extended commands preserve the validated lift-off field and the index echoed in the same reply.
            var bytes = Wire.Encode(output.Extended ? Wire.Long : report, _address, 0, set, first + (output.Extended ? 2 : 1), 0);
            bytes[Wire.Argument] = dpi.Argument;
            HidReportRequest request = output.Extended
                ? new(bytes, [(Wire.Index, Wire.Index), (output.Lod, fields.Lod)], output.X, true, secondInput: output.Y)
                : new(bytes, [(Wire.Index, Wire.ResolvedIndex)], output.X, true);
            DpiEncoding = new(output.Extended ? readDpi : Resolve(dpi, first), [request], null);
            DpiRange = limits;
        }

        HidReportSequence? polling = null, battery = null;
        if (caps.PollingRate)
        {
            var (query, rate) = Get(ops, CapabilityIds.PollingRateGet);
            var rates = HidByteLookup.Parse(rate["rates"], Wire.Short.Length, 1, 8000);
            polling = Query(query, first + 2, (state, frame) => state.Mouse = state.Mouse with
            {
                PollingRate = rates.Read(frame) ?? throw new InvalidDataException("hidpp.rate"),
            });
            var set = rate["set"];
            var offset = set["offset"].Integer(Wire.Argument, Wire.Short.Length - 1);
            if (caps.PollingRates.Count > 0)
            {
                var function = Set(ops[CapabilityIds.PollingRateSet], set);
                if (caps.PollingRates.Except(rates.Entries.Select(entry => entry.Value)).Any())
                    throw ops[CapabilityIds.PollingRateSet].Error("unsupported-rate");
                var bytes = Wire.Encode(report, _address, 0, function, first + 1, 0);
                PollingEncoding = new(Resolve(query, first), [new(bytes, [(Wire.Index, Wire.ResolvedIndex)], offset, false)],
                    caps.PollingRates.ToDictionary(hz => hz, rates.Encode));
            }
        }
        if (caps.Battery)
        {
            var (query, power) = Get(ops, CapabilityIds.BatteryGet);
            var decoder = new Battery(power);
            battery = Query(query, first + (polling is null ? 2 : 4),
                (state, frame) => state.Mouse = decoder.Decode(state.Mouse, frame, _unit));
        }
        Read = HidReportSequence.Join(readDpi, polling, battery);
    }

    private static void Match(PackJson field, int expected) => field.Integer(expected, expected);

    private static byte Set(PackJson op, PackJson rule)
    {
        op.Object("function", "type")["type"].Require(rule["type"].Text());
        var function = Wire.Function(rule["function"]);
        Match(op["function"], function);
        return function;
    }

    // A legacy pack may select a registered feature, never redefine its command or response fields.
    private (Operation Query, PackJson Layout) Get(PackJson ops, string capability)
    {
        var op = ops[capability].Object("request", "response");
        var request = op["request"].Object("feature", "function", "argument");
        var feature = request["feature"].HexId();
        var level = capability == CapabilityIds.BatteryGet && _unit == PackBatteryUnit.Level;
        foreach (var rule in Data[capability].Array(1, 32))
        {
            if (rule["feature"].HexId() != feature || level && !rule.Has("levelType")) continue;
            var function = Wire.Function(rule["function"]);
            var argument = rule[Wire.Receiver(_address) && rule.Has("receiverArgument") ? "receiverArgument" : "argument"].Byte();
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
            Match(response["offset"], value["offset"].Integer(Wire.Argument, Wire.Long.Length - 1));
            return (new(feature, function, argument, rule["version"].Byte()), rule);
        }
        throw request["feature"].Error("unsupported-feature");
    }

    private readonly record struct DpiFields(int X, int Y, int Lod)
    {
        internal bool Extended => Y != 0;

        internal static DpiFields Parse(PackJson rule)
        {
            var extended = rule.Has("y");
            var length = extended ? Wire.Long.Length : Wire.Short.Length;
            var x = rule["offset"].Integer(Wire.Argument + 1, length - 2);
            if (!extended) return new(x, 0, 0);
            var y = rule["y"].Integer(x + 2, length - 2);
            return new(x, y, rule["lod"].Integer(y + 2, length - 1));
        }
    }

    private sealed class Battery
    {
        private static readonly PackJson Rules = Data["battery"].Object("maxStatus", "charging", "criticalMax", "lowMax", "highMax");
        private static readonly byte MaxStatus = Rules["maxStatus"].Byte();
        private static readonly int[] Charging = Rules["charging"].Array(1, MaxStatus + 1).Select(x => x.Integer(0, MaxStatus)).ToArray();
        private static readonly int Critical = Rules["criticalMax"].Integer(0, 97);
        private static readonly int Low = Rules["lowMax"].Integer(Critical + 1, 98);
        private static readonly int High = Rules["highMax"].Integer(Low + 1, 99);
        private readonly int _value, _status, _flag;
        private readonly byte[]? _flags;
        private readonly byte? _unknown, _full;

        internal Battery(PackJson rule)
        {
            _value = rule["offset"].Integer(Wire.Argument, Wire.Short.Length - 1);
            _status = rule["status"].Integer(_value + 1, Wire.Short.Length - 1);
            if (rule.Has("flags"))
            {
                _flag = rule["flagOffset"].Integer(_value + 1, _status - 1);
                _flags = rule["flags"].Array(1, 16).Select(x => x.Byte()).ToArray();
            }
            if (rule.Has("unknownWhenCharging")) _unknown = rule["unknownWhenCharging"].Byte();
            if (rule.Has("fullStatus")) _full = (byte)rule["fullStatus"].Integer(0, MaxStatus);
        }

        internal PackMouseState Decode(PackMouseState state, byte[] power, PackBatteryUnit unit)
        {
            var value = power[_value];
            var status = power[_status];
            if (status > MaxStatus || value > 100 || _flags is not null && !_flags.Contains(power[_flag]))
                throw new InvalidDataException("hidpp.battery");
            var charging = Charging.Contains(status);
            if (charging && value == _unknown) return state with { Charging = true };
            if (status == _full) value = 100;
            if (unit == PackBatteryUnit.Percent) return state with { BatteryPercent = value, Charging = charging };
            var level = value <= Critical ? PackChargeLevel.Critical : value <= Low ? PackChargeLevel.Low :
                value <= High ? PackChargeLevel.High : PackChargeLevel.Full;
            return state with { ChargeLevel = level, Charging = charging };
        }
    }

    public PackMouseState ReplayAt(byte address, Func<byte[], byte[]> reply)
    {
        if (_address == Wire.DirectAddress ? address != Wire.DirectAddress : !Wire.Receiver(address))
            throw new ArgumentOutOfRangeException(nameof(address));
        return Read.Run(reply, address: (Wire.Address, address)).Mouse;
    }

    public byte[] EncodeCurrentDpi(Func<byte[], byte[]> reply, int x, int y) => EncodeDpi(reply, x, y).Single();
    public new byte[] EncodePolling(Func<byte[], byte[]> reply, int hz) => base.EncodePolling(reply, hz).Single();
}
