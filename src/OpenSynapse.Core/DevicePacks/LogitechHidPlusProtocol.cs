using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>HID++ 2.0 offline reports. The example address is not an identity or a saved feature index.</summary>
public sealed class LogitechHidPlusProtocol : IOfflineMouseProtocol
{
    private readonly record struct Operation(ushort Feature, byte Function, byte Argument, int Offset, byte MaxVersion);
    private readonly Operation _dpi;
    private readonly Operation? _battery, _polling;
    private readonly byte _report, _address, _software, _setDpi, _setRate;
    private readonly PackCapabilities _caps;

    internal static LogitechHidPlusProtocol Parse(PackJson json, int major, PackCapabilities caps) => new(json, major, caps);

    private LogitechHidPlusProtocol(PackJson json, int major, PackCapabilities caps)
    {
        json.Object("id", "major", "reportId", "deviceIndex", "softwareId", "operations");
        json["id"].Require("logitech.hidpp");
        json["major"].Integer(1, 1);
        if (major != 1) throw json["major"].Error("unsupported-version");
        _report = (byte)json["reportId"].Integer(16, 17);
        _address = json["deviceIndex"].Byte();
        if (_address != 0xff && _address is not (>= 1 and <= 6)) throw json["deviceIndex"].Error("device-index");
        _software = (byte)json["softwareId"].Integer(1, 10); // Six transactions, never the event id 0.
        _caps = caps;
        if (caps is not { CurrentDpi: { } limits, Stages: null, StageSwitch: PackStageSwitch.None })
            throw json.Error("hidpp-capabilities");
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.PollingRate != ops.Has(CapabilityIds.PollingRateGet) ||
            caps.EncodeCurrentDpi != ops.Has(CapabilityIds.CurrentDpiSet) ||
            (caps.PollingRates.Count > 0) != ops.Has(CapabilityIds.PollingRateSet)) throw ops.Error("capability-mismatch");

        _dpi = Get(ops[CapabilityIds.CurrentDpiGet], CapabilityIds.CurrentDpiGet);
        var xy = _dpi.Feature == 0x2202;
        if (limits.IndependentAxes != xy) throw ops.Error("dpi-axes");
        if (caps.EncodeCurrentDpi) _setDpi = Set(ops[CapabilityIds.CurrentDpiSet], xy ? 6 : 3, xy ? "u16be-xy-lod" : "u16be");
        if (caps.Battery) _battery = Get(ops[CapabilityIds.BatteryGet], CapabilityIds.BatteryGet);
        if (caps.PollingRate) _polling = Get(ops[CapabilityIds.PollingRateGet], CapabilityIds.PollingRateGet);
        if (caps.PollingRates.Count == 0) return;
        var extended = _polling?.Feature == 0x8061;
        _setRate = Set(ops[CapabilityIds.PollingRateSet], extended ? 3 : 2, extended ? "rate-index" : "interval-ms");
        if (caps.PollingRates.Any(hz => RateCode(hz) < 0)) throw ops[CapabilityIds.PollingRateSet].Error("unsupported-rate");
    }

    private static byte Set(PackJson op, int function, string type)
    {
        op.Object("function", "type")["type"].Require(type);
        return (byte)op["function"].Integer(function, function);
    }

    private Operation Get(PackJson op, string capability)
    {
        var request = op.Object("request", "response")["request"].Object("feature", "function", "argument");
        var feature = request["feature"].HexId();
        var (function, argument, type, offset, version) = (capability, feature) switch
        {
            (CapabilityIds.CurrentDpiGet, 0x2201) => (2, 0, "u16be", 5, 2),
            (CapabilityIds.CurrentDpiGet, 0x2202) => (5, 0, "u16be-xy", 5, 0),
            (CapabilityIds.PollingRateGet, 0x8060) => (1, 0, "interval-ms", 4, 0),
            (CapabilityIds.PollingRateGet, 0x8061) => (2, _address == 0xff ? 0 : 1, "rate-index", 4, 0),
            (CapabilityIds.BatteryGet, 0x1000) => (0, 0, _caps.BatteryUnit == PackBatteryUnit.Level ? "coarse" : "mileage", 4, 1),
            (CapabilityIds.BatteryGet, 0x1004) when _caps.BatteryUnit == PackBatteryUnit.Percent => (1, 0, "unified", 4, 5),
            _ => throw request["feature"].Error("unsupported-feature"),
        };
        var response = op["response"];
        if (feature == 0x2202)
        {
            response.Object("type", "offset", "y", "lod");
            response["y"].Integer(9, 9);
            response["lod"].Integer(13, 13);
        }
        else if (capability == CapabilityIds.BatteryGet)
            response.Object("type", "offset", "status")["status"].Integer(6, 6);
        else response.Object("type", "offset");
        response["type"].Require(type);
        return new(feature, (byte)request["function"].Integer(function, function),
            (byte)request["argument"].Integer(argument, argument), response["offset"].Integer(offset, offset), (byte)version);
    }

    // ROOT returns a session-local index. Even two consecutive replays may use different indices.
    private sealed class Exchange(LogitechHidPlusProtocol codec, byte address, Func<byte[], byte[]> reply)
    {
        private int _software = codec._software;
        private readonly HashSet<byte> _indices = [];

        public byte[] Frame(byte index, byte function, bool longReport = false)
        {
            var report = longReport ? (byte)0x11 : codec._report;
            var bytes = new byte[report == 0x10 ? 7 : 20];
            (bytes[0], bytes[1], bytes[2], bytes[3]) = (report, address, index, (byte)((function << 4) | _software++));
            return bytes;
        }

        private byte[] Query(byte[] request)
        {
            var index = request[2];
            var function = request[3];
            var response = reply(request);
            if (response.Length is not (7 or 20)) throw new InvalidDataException("hidpp.length");
            if (response[0] != (response.Length == 7 ? 0x10 : 0x11) || response[0] < codec._report)
                throw new InvalidDataException("hidpp.report");
            if (response[1] != address) throw new InvalidDataException("hidpp.address");
            if (response[2] == 0xff) throw new InvalidDataException("hidpp.error");
            if (response[2] != index || response[3] != function) throw new InvalidDataException("hidpp.transaction");
            return response;
        }

        public byte Resolve(Operation op)
        {
            var root = Frame(0, 0);
            BinaryPrimitives.WriteUInt16BigEndian(root.AsSpan(4), op.Feature);
            var response = Query(root);
            if (response[4] is 0 or 0xff || !_indices.Add(response[4])) throw new InvalidDataException("hidpp.feature-index");
            if (response[6] > op.MaxVersion) throw new InvalidDataException("hidpp.feature-version");
            return response[4];
        }

        public byte[] Read(Operation op, byte index)
        {
            var request = Frame(index, op.Function);
            request[4] = op.Argument;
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
        if (_address == 0xff ? address != 0xff : address is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(address));
        var wire = new Exchange(this, address, reply);
        var (x, y, _) = Dpi(wire.Read(_dpi, wire.Resolve(_dpi)));
        int? hz = null;
        if (_polling is { } polling)
        {
            var raw = wire.Read(polling, wire.Resolve(polling))[polling.Offset];
            hz = polling.Feature switch
            {
                0x8060 when raw is >= 1 and <= 8 && 1000 % raw == 0 => 1000 / raw,
                0x8061 when raw <= 6 => 125 << raw,
                _ => throw new InvalidDataException("hidpp.rate"),
            };
        }
        var state = new PackMouseState(CurrentDpi: (x, y), PollingRate: hz);
        if (_battery is not { } battery) return state;
        var power = wire.Read(battery, wire.Resolve(battery));
        var value = power[battery.Offset];
        var status = power[6];
        if (status > 4 || value > 100 || battery.Feature == 0x1004 && power[5] is not (1 or 2 or 4 or 8))
            throw new InvalidDataException("hidpp.battery");
        var charging = status is 1 or 2 or 4;
        if (battery.Feature == 0x1000 && charging && value == 0) return state with { Charging = true };
        if (battery.Feature == 0x1000 && status == 3) value = 100;
        if (_caps.BatteryUnit == PackBatteryUnit.Percent) return state with { BatteryPercent = value, Charging = charging };
        var level = value switch
        {
            <= 10 => PackChargeLevel.Critical, < 30 => PackChargeLevel.Low, <= 80 => PackChargeLevel.High, _ => PackChargeLevel.Full,
        };
        return state with { ChargeLevel = level, Charging = charging };
    }

    private (int X, int Y, byte Lod) Dpi(byte[] row)
    {
        if (row[4] != _dpi.Argument) throw new InvalidDataException("hidpp.sensor");
        var xy = _dpi.Feature == 0x2202;
        if (xy && (row.Length != 20 || row[13] > 3)) throw new InvalidDataException("hidpp.extended-dpi");
        var x = BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(_dpi.Offset));
        var y = xy ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(9)) : x;
        if (!_caps.CurrentDpi!.Accepts(x, y)) throw new InvalidDataException("hidpp.dpi");
        return (x, y, xy ? row[13] : (byte)0);
    }

    // The callback only sees queries. Encoded changes stay in memory and cannot reach a device session.
    public byte[] EncodeCurrentDpi(Func<byte[], byte[]> reply, int x, int y)
    {
        if (!_caps.EncodeCurrentDpi || !_caps.CurrentDpi!.Accepts(x, y)) throw new ArgumentOutOfRangeException(nameof(x));
        var wire = new Exchange(this, _address, reply);
        var index = wire.Resolve(_dpi);
        var xy = _dpi.Feature == 0x2202;
        var lod = xy ? Dpi(wire.Read(_dpi, index)).Lod : (byte)0;
        var frame = wire.Frame(index, _setDpi, xy);
        frame[4] = _dpi.Argument;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), (ushort)x);
        if (xy)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(7), (ushort)y);
            frame[9] = lod;
        }
        return frame;
    }

    private int RateCode(int hz) => _polling?.Feature == 0x8061 ? hz switch
    {
        125 => 0, 250 => 1, 500 => 2, 1000 => 3, 2000 => 4, 4000 => 5, 8000 => 6, _ => -1,
    } : hz is 125 or 200 or 250 or 500 or 1000 ? 1000 / hz : -1;

    public byte[] EncodePolling(Func<byte[], byte[]> reply, int hz)
    {
        if (_polling is not { } op || !_caps.PollingRates.Contains(hz)) throw new ArgumentOutOfRangeException(nameof(hz));
        var wire = new Exchange(this, _address, reply);
        var frame = wire.Frame(wire.Resolve(op), _setRate);
        frame[4] = (byte)RateCode(hz);
        return frame;
    }
}
