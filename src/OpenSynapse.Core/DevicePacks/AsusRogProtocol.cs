using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>ASUS mouse pages. Frames include the leading HID report ID, even when it is zero.</summary>
public sealed class AsusRogProtocol : IOfflineMouseProtocol
{
    private static readonly int[] RateCodes = [125, 250, 500, 1000, 2000, 4000, 8000];
    private readonly int _length, _power, _charging, _slot, _slots, _active, _count, _offset, _scale, _bias, _rate, _mask;
    private readonly bool _xy, _quarters, _zeroBased;
    private readonly byte _reportId;
    private readonly byte[] _profile, _rows, _polling, _setRate, _commit;
    private readonly byte[]? _battery, _colors, _select, _booster;
    private readonly int _rgb;
    private readonly int[] _rates;
    private readonly PackDpiRange _range;

    internal static AsusRogProtocol Parse(PackJson json, string id, int major, PackCapabilities caps) => new(json, id, major, caps);

    private AsusRogProtocol(PackJson json, string id, int major, PackCapabilities caps)
    {
        json.Object("id", "major", "length", "reportId", "operations", "commit", "booster");
        json["id"].Require(id);
        _xy = id == "asus.rog-xy";
        if (major != 1) throw json["major"].Error("unsupported-version");
        json["major"].Integer(1, 1);
        _length = json["length"].Integer(64, 65);
        if (json.Has("reportId"))
        {
            _reportId = json["reportId"].Byte();
            if (_reportId != 0 && !(_reportId == 3 && _length == 64 && _xy)) throw json["reportId"].Error("report-id");
        }
        if (caps is not { BatteryUnit: PackBatteryUnit.Percent or PackBatteryUnit.None, CurrentDpi: null, PollingRate: true,
            StageSwitch: PackStageSwitch.DedicatedCommand or PackStageSwitch.None,
            Stages: { MinCount: >= 2, MaxCount: <= 4, IndependentAxes: false } range })
            throw json.Error("rog-capabilities");
        _range = range;
        var ops = json["operations"].Object(CapabilityIds.BatteryGet, CapabilityIds.DpiStagesGet,
            CapabilityIds.PollingRateGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateSet);
        if (caps.Battery != ops.Has(CapabilityIds.BatteryGet) || caps.CanSwitchStage != ops.Has(CapabilityIds.DpiStagesSet))
            throw ops.Error("capability-mismatch");
        if (caps.Battery)
        {
            var power = ops[CapabilityIds.BatteryGet].Object("request", "response");
            _battery = Header(power["request"], 3, 0x12);
            var battery = power["response"].Object("percent", "quarters", "charging");
            _quarters = battery.Has("quarters");
            if (_quarters == battery.Has("percent")) throw battery.Error("battery-unit");
            _power = Offset(battery[_quarters ? "quarters" : "percent"]);
            _charging = Offset(battery["charging"]);
            if (_charging == _power) throw battery.Error("overlap");
        }

        var table = ops[CapabilityIds.DpiStagesGet].Object("profile", "colors", "request", "response");
        var profile = table["profile"].Object("request", "response");
        _profile = Header(profile["request"], 4, 0x12);
        var status = profile["response"].Object("slot", "slots", "active", "activeBase", "count");
        _slot = Offset(status["slot"]);
        _slots = status["slots"].Integer(1, 5);
        _active = Offset(status["active"]);
        _zeroBased = status.Has("activeBase") && status["activeBase"].Integer(0, 1) == 0;
        _count = range.MinCount == range.MaxCount && !status.Has("count") ? -1 : Offset(status["count"]);
        if (_slot == _active || _slot == _count || _active == _count) throw status.Error("overlap");
        _rows = Header(table["request"], 4, 0x12);
        var rows = table["response"].Object("type", "offset", "scale", "bias");
        rows["type"].Require(_xy ? "u16le-xy" : "u16le");
        var rowBytes = (_xy ? 4 : 2) * range.MaxCount;
        _offset = rows["offset"].Integer(4, _length - rowBytes);
        _scale = rows["scale"].Integer(1, 100);
        _bias = rows["bias"].Integer(0, 1);
        if (range.StepDpi % _scale != 0 || range.MinDpi % _scale != 0) throw rows.Error("dpi-scale");
        if (table.Has("colors"))
        {
            var colors = table["colors"].Object("request", "response");
            _colors = Header(colors["request"], 4, 0x12);
            var rgb = colors["response"].Object("offset", "type");
            rgb["type"].Require("rgb8");
            _rgb = rgb["offset"].Integer(4, _length - 3 * range.MaxCount);
        }

        var polling = ops[CapabilityIds.PollingRateGet].Object("request", "response");
        _polling = Header(polling["request"], 4, 0x12);
        var rate = polling["response"].Object("offset", "mask", "values");
        _rate = Offset(rate["offset"]);
        _mask = rate["mask"].Byte();
        if (_mask is not (7 or 255)) throw rate["mask"].Error("polling-mask");
        // Scalar devices put both fields on 12 04 00. Read it once, with disjoint byte ranges.
        if (!_xy && (!_rows.SequenceEqual(_polling) || _rate >= _offset && _rate < _offset + rowBytes))
            throw rate.Error("scalar-page");
        _rates = rate["values"].Array(1, 7).Select(v => v.Integer(125, 8000)).ToArray();
        if (!_rates.SequenceEqual(caps.PollingRates) || !_rates.SequenceEqual(RateCodes.Intersect(_rates)))
            throw rate.Error("polling-values");
        if (json.Has("booster"))
        {
            _booster = Header(json["booster"], 4, 0x7D);
            if (_booster is not [3, 0x7D, 0x20, 2] || !_rates.SequenceEqual(RateCodes)) throw json.Error("booster-layout");
        }
        if (caps.CanSwitchStage) _select = SetHeader(ops[CapabilityIds.DpiStagesSet], _zeroBased ? "stage0" : "stage1");
        _setRate = SetHeader(ops[CapabilityIds.PollingRateSet], "rateIndex");
        _commit = Header(json["commit"], 3, 0x50);
        var pages = new List<byte[]> { _profile, _rows };
        if (_xy) pages.Add(_polling);
        if (_colors is not null) pages.Add(_colors);
        if (pages.DistinctBy(h => (h[2], h[3])).Count() != pages.Count ||
            pages.Any(h => h[2] == _battery?[2]) || _select?.SequenceEqual(_setRate) == true)
            throw ops.Error("ambiguous-headers");
    }

    private int Offset(PackJson field) => field.Integer(4, _length - 1);

    private byte[] Header(PackJson request, int size, byte command)
    {
        var bytes = request.Object("bytes")["bytes"].Array(size, size).Select(b => b.Byte()).ToArray();
        if (bytes[0] != _reportId || bytes[1] != command) throw request.Error("report-or-command");
        return bytes;
    }

    private byte[] SetHeader(PackJson op, string field)
    {
        op.Object("request", "field")["field"].Require(field);
        return Header(op["request"], 5, 0x51);
    }

    private byte[] Frame(byte[] header, byte value = 0)
    {
        var frame = new byte[_length];
        header.CopyTo(frame, 0);
        frame[header.Length] = value;
        return frame;
    }

    public PackMouseState Replay(Func<byte[], byte[]> reply)
    {
        byte[] Query(byte[] header)
        {
            var data = reply(Frame(header));
            if (data.Length != _length) throw new InvalidDataException("rog.length");
            if (!data.AsSpan().StartsWith(header)) throw new InvalidDataException("rog.header");
            return data;
        }
        (byte Slot, byte Active, int Count) Profile()
        {
            var page = Query(_profile);
            var count = _count < 0 ? _range.MaxCount : page[_count];
            var active = page[_active] + (_zeroBased ? 1 : 0);
            if (page[_slot] >= _slots || count < _range.MinCount || count > _range.MaxCount ||
                active < 1 || active > count) throw new InvalidDataException("rog.profile");
            return (page[_slot], (byte)active, count);
        }

        if (_booster is not null && Query(_booster)[5] != 1) throw new InvalidDataException("rog.booster");
        int? percent = null;
        bool? charging = null;
        if (_battery is not null)
        {
            var battery = Query(_battery);
            percent = battery[_power] * (_quarters ? 25 : 1);
            if (percent > 100 || battery[_charging] > 1) throw new InvalidDataException("rog.battery");
            charging = battery[_charging] == 1;
        }
        var profile = Profile();
        var data = Query(_rows);
        int Dpi(int i) => (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i)) + _bias) * _scale;
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(profile.Count);
        for (byte n = 1; n <= profile.Count; n++)
        {
            var i = _offset + (n - 1) * (_xy ? 4 : 2);
            var x = Dpi(i);
            rows.Add(new(n, x, _xy ? Dpi(i + 2) : x));
        }
        var table = new PackStageTable(profile.Active, rows.MoveToImmutable());
        if (!table.Fits(_range)) throw new InvalidDataException("rog.dpi");
        if (_colors is not null)
        {
            var rgb = Query(_colors);
            table = table with { Colors = [.. Enumerable.Range(0, profile.Count).Select(i => _rgb + 3 * i)
                .Select(i => (rgb[i], rgb[i + 1], rgb[i + 2]))] };
        }
        var rate = (_xy ? Query(_polling) : data)[_rate] & _mask;
        if (rate >= RateCodes.Length || !_rates.Contains(RateCodes[rate])) throw new InvalidDataException("rog.rate");
        // Never combine pages captured across a profile or stage switch.
        if (profile != Profile()) throw new InvalidDataException("rog.profile-changed");
        return new(percent, charging, table, RateCodes[rate]);
    }

    byte[][] IOfflineMouseProtocol.Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        var (change, commit) = action.Has("hz") ? EncodePolling(action["hz"].Integer(1, 8000)) :
            action.Has("stage") ? EncodeSelection(Replay(reply).Stages!, action["stage"].Byte()) : throw action.Error("unsupported-operation");
        return [change, commit];
    }

    public (byte[] Change, byte[] Commit) EncodeSelection(PackStageTable baseline, byte stage)
    {
        if (_select is null || !baseline.Fits(_range) || stage < 1 || stage > baseline.Stages.Length)
            throw new ArgumentOutOfRangeException(nameof(stage));
        return (Frame(_select, _zeroBased ? (byte)(stage - 1) : stage), Frame(_commit));
    }

    public (byte[] Change, byte[] Commit) EncodePolling(int hz)
    {
        if (!_rates.Contains(hz)) throw new ArgumentOutOfRangeException(nameof(hz));
        return (Frame(_setRate, (byte)Array.IndexOf(RateCodes, hz)), Frame(_commit));
    }
}
