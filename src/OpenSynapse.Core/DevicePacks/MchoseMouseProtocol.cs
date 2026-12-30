using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class MchoseMouseProtocol : IOfflineMouseProtocol
{
    private static readonly PackJson Layouts = TrustedHidData.Load("mchose-mouse");
    private sealed record Link(string Name, HidByteField Rate, HidByteField Active, int WriteOffset);
    private readonly HidReportExchange _battery, _config;
    private readonly HidReportRequest? _setRate;
    private readonly string _headerError;
    private readonly int? _invertFrom, _y;
    private readonly (int Offset, byte[] Bytes, string Error)? _identity;
    private readonly int _percent, _charging, _rateBase, _activeBase, _count, _x;
    private readonly bool _zeroYUsesX;
    private readonly int[] _rates;
    private readonly PackDpiRange _limits;
    private readonly Link[] _links;
    private readonly Link _link;

    internal static MchoseMouseProtocol Parse(PackJson spec, string id, int major, PackCapabilities caps, string layout)
    {
        spec.Object("id", "major", "link", "rates", "config", "battery");
        spec["id"].Require(id);
        if (major != 1) throw spec.Error("unsupported-version");
        spec["major"].Integer(1, 1);
        return new(spec, caps, Layouts[layout]);
    }

    private MchoseMouseProtocol(PackJson spec, PackCapabilities caps, PackJson data)
    {
        data.Object("commandOffset", "invertFrom", "headerError", "battery", "config", "rates", "rateBase", "activeBase",
            "links", "setRate", "stages");
        var command = data["commandOffset"].Integer(1, 64);
        _headerError = data["headerError"].Text();
        if (data.Has("invertFrom")) _invertFrom = data["invertFrom"].Integer(1, command);
        var battery = data["battery"].Object("request", "responseId", "identity", "percentOffset", "chargingOffset");
        _battery = Report(battery);
        _config = Report(data["config"].Object("request", "responseId"));
        if (data.Has("setRate")) _setRate = HidReportRequest.Parse(data["setRate"], 65, null, null);
        _percent = battery["percentOffset"].Integer(command + 1, _battery.Length - 1);
        _charging = battery["chargingOffset"].Integer(command + 1, _battery.Length - 1);
        if (battery.Has("identity"))
        {
            var identity = battery["identity"].Object("offset", "bytes", "error");
            var bytes = identity["bytes"].Array(1, _battery.Length).Select(value => value.Byte()).ToArray();
            _identity = (identity["offset"].Integer(command + 1, _battery.Length - bytes.Length), bytes, identity["error"].Text());
        }

        _rates = data["rates"].Array(1, 16).Select(v => v.Integer(125, 8000)).ToArray();
        _rateBase = data["rateBase"].Integer(0, 1);
        _activeBase = data["activeBase"].Integer(0, 1);
        var stages = data["stages"].Object("countOffset", "minCount", "maxCount", "type", "xOffset", "yOffset",
            "zeroYUsesX", "minDpi", "maxDpi", "stepDpi");
        stages["type"].Require("u16le");
        var minCount = stages["minCount"].Integer(1, 16);
        var maxCount = stages["maxCount"].Integer(minCount, 16);
        var minDpi = stages["minDpi"].Integer(1, ushort.MaxValue);
        _limits = new(minCount, maxCount, minDpi, stages["maxDpi"].Integer(minDpi, ushort.MaxValue),
            stages["stepDpi"].Integer(1, ushort.MaxValue), stages.Has("yOffset"));
        _count = stages["countOffset"].Integer(command + 1, _config.Length - 1);
        var lastAxisStart = _config.Length - sizeof(ushort) * maxCount;
        _x = stages["xOffset"].Integer(command + 1, lastAxisStart);
        if (_limits.IndependentAxes) _y = stages["yOffset"].Integer(command + 1, lastAxisStart);
        _zeroYUsesX = stages.Has("zeroYUsesX") && stages["zeroYUsesX"].Boolean();

        if (caps.BatteryUnit != PackBatteryUnit.Percent || caps.Stages != _limits || !caps.PollingRate ||
            caps.StageSwitch != PackStageSwitch.None || caps.CurrentDpi is not null ||
            !caps.PollingRates.SequenceEqual(_setRate is null ? Array.Empty<int>() : _rates)) throw spec.Error("mchose-capabilities");
        if (!spec["rates"].Array(_rates.Length, _rates.Length).Select(v => v.Integer(125, 8000)).SequenceEqual(_rates) ||
            spec["battery"].Byte() != _battery.EncodeRequest()[command] || spec["config"].Byte() != _config.EncodeRequest()[command])
            throw spec.Error("mchose-layout");

        _links = data["links"].Array(1, 16).Select(link =>
        {
            link.Object("name", "rate", "active", "writeOffset");
            var rate = HidByteField.Parse(link["rate"].Object("offset", "mask"), _config.Length);
            var active = HidByteField.Parse(link["active"].Object("offset", "mask"), _config.Length);
            if (rate.Offset == active.Offset && (rate.Mask & active.Mask) != 0) throw link.Error("overlap");
            return new Link(link["name"].Text(), rate, active,
                _setRate is null ? -1 : link["writeOffset"].Integer(command + 1, _setRate.Length - 1));
        }).ToArray();
        if (_setRate is not null && _links.DistinctBy(link => link.WriteOffset).Count() != _links.Length)
            throw data["links"].Error("overlap");
        var selected = spec["link"].Text();
        _link = _links.SingleOrDefault(link => link.Name == selected) ?? throw spec.Error("mchose-link");

        HidReportExchange Report(PackJson operation)
        {
            var request = HidReportRequest.Parse(operation["request"], 65, null, null);
            if (command >= request.Length) throw operation.Error("command-offset");
            var header = new Dictionary<int, byte> { [0] = operation["responseId"].Byte(), [command] = request.Encode()[command] };
            return new(request, request.Length, header, null, null, null);
        }
    }

    // Templates and field offsets use the complete, decoded report. Never mutate a caller's reply buffer.
    private byte[] Transform(byte[] frame)
    {
        if (_invertFrom is int start)
            for (var i = start; i < frame.Length; i++) frame[i] = (byte)~frame[i];
        return frame;
    }

    private byte[] Query(HidReportExchange operation, Func<byte[], byte[]> reply)
    {
        var response = reply(Transform(operation.EncodeRequest()));
        if (_invertFrom.HasValue && response.Length == operation.Length) response = Transform([.. response]);
        try { operation.Validate(response); }
        catch (InvalidDataException error) { throw new InvalidDataException(_headerError, error); }
        return response;
    }

    public PackMouseState Replay(Func<byte[], byte[]> reply) => Read(reply).State;

    private (PackMouseState State, byte[] Config) Read(Func<byte[], byte[]> reply)
    {
        var power = Query(_battery, reply);
        if (_identity is { } identity && !power.AsSpan(identity.Offset).StartsWith(identity.Bytes))
            throw new InvalidDataException(identity.Error);
        var percent = power[_percent];
        var charging = power[_charging];
        if (percent > 100 || charging > 1) throw new InvalidDataException("mchose.power");
        var data = Query(_config, reply);
        var rate = _link.Rate.Read(data) - _rateBase;
        var count = data[_count];
        var active = _link.Active.Read(data) + 1 - _activeBase;
        if (rate < 0 || rate >= _rates.Length || count < _limits.MinCount || count > _limits.MaxCount || active < 1 || active > count)
            throw new InvalidDataException("mchose.config");
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(count);
        for (int i = 0; i < count; i++)
        {
            ushort Axis(int start) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + i * sizeof(ushort)));
            var x = Axis(_x);
            var y = _y is int offset ? Axis(offset) : x;
            rows.Add(new((byte)(i + 1), x, _zeroYUsesX && y == 0 ? x : y));
        }
        var table = new PackStageTable((byte)active, rows.MoveToImmutable());
        if (!table.Fits(_limits)) throw new InvalidDataException("mchose.dpi");
        return (new(percent, charging == 1, table, _rates[rate]), data);
    }

    byte[][] IOfflineMouseProtocol.Encode(PackJson action, Func<byte[], byte[]> reply) =>
        action.Has("hz") ? [EncodeRate(reply, action["hz"].Integer(1, 8000))] : throw action.Error("unsupported-operation");

    internal byte[] EncodeRate(Func<byte[], byte[]> reply, int hz)
    {
        int index = Array.IndexOf(_rates, hz);
        if (_setRate is null || index < 0) throw new InvalidDataException("mchose.rate");
        // The output replaces all links. Read the untouched codes from the same validated snapshot.
        var data = Read(reply).Config;
        var frame = _setRate.Encode();
        foreach (var link in _links)
        {
            var code = link == _link ? index + _rateBase : link.Rate.Read(data);
            if (code < _rateBase || code - _rateBase >= _rates.Length) throw new InvalidDataException("mchose.other-rate");
            frame[link.WriteOffset] = (byte)code;
        }
        return Transform(frame);
    }
}
