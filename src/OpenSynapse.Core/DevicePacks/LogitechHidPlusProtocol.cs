using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>HID++ 2.0 offline reports. The example address is not an identity or a saved feature index.</summary>
public sealed class LogitechHidPlusProtocol : IOfflineMouseProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("logitech-hidpp").Object("frame", "battery",
        CapabilityIds.CurrentDpiGet, CapabilityIds.PollingRateGet, CapabilityIds.BatteryGet);
    private static readonly HidIndexedReport Wire = new(Data["frame"]);
    private readonly record struct Operation(ushort Feature, byte Function, byte Argument, byte MaxVersion);
    private sealed record Polling(Operation Query, HidByteLookup Rates, byte Function, int Offset);
    private readonly Operation _dpi;
    private readonly DpiFields _readDpi, _writeDpi;
    private readonly Polling? _polling;
    private readonly Battery? _battery;
    private readonly HidReportRequest _report;
    private readonly byte _address, _software, _setDpi, _maxLod;
    private readonly PackCapabilities _caps;

    internal static LogitechHidPlusProtocol Parse(PackJson json, int major, PackCapabilities caps) => new(json, major, caps);

    private LogitechHidPlusProtocol(PackJson json, int major, PackCapabilities caps)
    {
        json.Object("id", "major", "reportId", "deviceIndex", "softwareId", "operations");
        json["id"].Require("logitech.hidpp");
        json["major"].Integer(1, 1);
        if (major != 1) throw json["major"].Error("unsupported-version");
        var id = json["reportId"].Byte();
        _report = id == Wire.ShortId ? Wire.Short : id == Wire.LongId ? Wire.Long : throw json["reportId"].Error("integer-range");
        _address = json["deviceIndex"].Byte();
        if (_address != Wire.DirectAddress && !Wire.Receiver(_address)) throw json["deviceIndex"].Error("device-index");
        _software = (byte)json["softwareId"].Integer(1, Wire.SoftwareMax); // Reserve all six transactions; zero is an event.
        _caps = caps;
        if (caps is not { CurrentDpi: { } limits, Stages: null, StageSwitch: PackStageSwitch.None })
            throw json.Error("hidpp-capabilities");
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.PollingRate != ops.Has(CapabilityIds.PollingRateGet) ||
            caps.EncodeCurrentDpi != ops.Has(CapabilityIds.CurrentDpiSet) ||
            (caps.PollingRates.Count > 0) != ops.Has(CapabilityIds.PollingRateSet)) throw ops.Error("capability-mismatch");

        var (dpi, layout) = Get(ops, CapabilityIds.CurrentDpiGet);
        _dpi = dpi;
        _readDpi = DpiFields.Parse(layout);
        _writeDpi = DpiFields.Parse(layout["set"]);
        if (_readDpi.Extended) _maxLod = layout["maxLod"].Byte();
        if (limits.IndependentAxes != _readDpi.Extended || _readDpi.Extended != _writeDpi.Extended) throw ops.Error("dpi-axes");
        if (caps.EncodeCurrentDpi) _setDpi = Set(ops[CapabilityIds.CurrentDpiSet], layout["set"]);
        if (caps.Battery)
        {
            var (query, power) = Get(ops, CapabilityIds.BatteryGet);
            _battery = new(query, power);
        }
        if (caps.PollingRate)
        {
            var (query, rate) = Get(ops, CapabilityIds.PollingRateGet);
            var rates = HidByteLookup.Parse(rate["rates"], Wire.Short.Length, 1, 8000);
            var set = rate["set"];
            var function = caps.PollingRates.Count > 0 ? Set(ops[CapabilityIds.PollingRateSet], set) : (byte)0;
            if (caps.PollingRates.Except(rates.Entries.Select(entry => entry.Value)).Any())
                throw ops[CapabilityIds.PollingRateSet].Error("unsupported-rate");
            _polling = new(query, rates, function, set["offset"].Integer(Wire.Argument, Wire.Short.Length - 1));
        }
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
        var level = capability == CapabilityIds.BatteryGet && _caps.BatteryUnit == PackBatteryUnit.Level;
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
        internal Operation Query { get; }
        private readonly int _value, _status, _flag;
        private readonly byte[]? _flags;
        private readonly byte? _unknown, _full;

        internal Battery(Operation query, PackJson rule)
        {
            Query = query;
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

    // ROOT returns a session-local index. Even two consecutive replays may use different indices.
    private sealed class Exchange(LogitechHidPlusProtocol codec, byte address, Func<byte[], byte[]> reply)
    {
        private int _software = codec._software;
        private readonly HashSet<byte> _indices = [];

        public byte[] Frame(byte index, byte function, bool longReport = false, ushort feature = 0) =>
            Wire.Encode(longReport ? Wire.Long : codec._report, address, index, function, _software++, feature);

        private byte[] Query(byte[] request)
        {
            var index = request[Wire.Index];
            var transaction = request[Wire.Transaction];
            var response = reply(request);
            var id = response.Length == Wire.Short.Length ? Wire.ShortId :
                response.Length == Wire.Long.Length ? Wire.LongId : throw new InvalidDataException("hidpp.length");
            if (response[0] != id || response.Length < codec._report.Length) throw new InvalidDataException("hidpp.report");
            if (response[Wire.Address] != address) throw new InvalidDataException("hidpp.address");
            if (response[Wire.Index] == Wire.ErrorIndex) throw new InvalidDataException("hidpp.error");
            if (response[Wire.Index] != index || response[Wire.Transaction] != transaction) throw new InvalidDataException("hidpp.transaction");
            return response;
        }

        public byte Resolve(Operation op)
        {
            var response = Query(Frame(Wire.RootIndex, Wire.RootFunction, feature: op.Feature));
            var index = response[Wire.ResolvedIndex];
            if (index == Wire.RootIndex || index == Wire.ErrorIndex || !_indices.Add(index)) throw new InvalidDataException("hidpp.feature-index");
            if (response[Wire.Version] > op.MaxVersion) throw new InvalidDataException("hidpp.feature-version");
            return index;
        }

        public byte[] Read(Operation op, byte? resolved = null)
        {
            var request = Frame(resolved ?? Resolve(op), op.Function);
            request[Wire.Argument] = op.Argument;
            return Query(request);
        }
    }

    public PackMouseState Replay(Func<byte[], byte[]> reply) => ReplayAt(_address, reply);

    byte[][] IOfflineMouseProtocol.Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        if (action.Has("dpi"))
        {
            var xy = action["dpi"].Array(2, 2);
            return [EncodeCurrentDpi(reply, xy[0].Integer(1, 65535), xy[1].Integer(1, 65535))];
        }
        if (action.Has("hz")) return [EncodePolling(reply, action["hz"].Integer(1, 8000))];
        throw action.Error("unsupported-operation");
    }

    public PackMouseState ReplayAt(byte address, Func<byte[], byte[]> reply)
    {
        if (_address == Wire.DirectAddress ? address != Wire.DirectAddress : !Wire.Receiver(address))
            throw new ArgumentOutOfRangeException(nameof(address));
        var wire = new Exchange(this, address, reply);
        var (x, y, _) = Dpi(wire.Read(_dpi));
        int? hz = null;
        if (_polling is { } polling)
            hz = polling.Rates.Read(wire.Read(polling.Query)) ?? throw new InvalidDataException("hidpp.rate");
        var state = new PackMouseState(CurrentDpi: (x, y), PollingRate: hz);
        return _battery is { } battery ? battery.Decode(state, wire.Read(battery.Query), _caps.BatteryUnit) : state;
    }

    private (int X, int Y, byte Lod) Dpi(byte[] row)
    {
        if (row[Wire.Argument] != _dpi.Argument) throw new InvalidDataException("hidpp.sensor");
        if (_readDpi.Extended && (row.Length != Wire.Long.Length || row[_readDpi.Lod] > _maxLod))
            throw new InvalidDataException("hidpp.extended-dpi");
        var x = BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(_readDpi.X));
        var y = _readDpi.Extended ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(_readDpi.Y)) : x;
        if (!_caps.CurrentDpi!.Accepts(x, y)) throw new InvalidDataException("hidpp.dpi");
        return (x, y, _readDpi.Extended ? row[_readDpi.Lod] : (byte)0);
    }

    // The callback only sees queries. Encoded changes stay in memory and cannot reach a device session.
    public byte[] EncodeCurrentDpi(Func<byte[], byte[]> reply, int x, int y)
    {
        if (!_caps.EncodeCurrentDpi || !_caps.CurrentDpi!.Accepts(x, y)) throw new ArgumentOutOfRangeException(nameof(x));
        var wire = new Exchange(this, _address, reply);
        var index = wire.Resolve(_dpi);
        var lod = _writeDpi.Extended ? Dpi(wire.Read(_dpi, index)).Lod : (byte)0;
        var frame = wire.Frame(index, _setDpi, _writeDpi.Extended);
        frame[Wire.Argument] = _dpi.Argument;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_writeDpi.X), (ushort)x);
        if (_writeDpi.Extended)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_writeDpi.Y), (ushort)y);
            frame[_writeDpi.Lod] = lod;
        }
        return frame;
    }

    public byte[] EncodePolling(Func<byte[], byte[]> reply, int hz)
    {
        if (_polling is not { } op || !_caps.PollingRates.Contains(hz)) throw new ArgumentOutOfRangeException(nameof(hz));
        var wire = new Exchange(this, _address, reply);
        var frame = wire.Frame(wire.Resolve(op.Query), op.Function);
        frame[op.Offset] = op.Rates.Encode(hz);
        return frame;
    }
}
