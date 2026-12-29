using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>In-memory L2 vectors only. The HID host never consumes a package's template.</summary>
public sealed class OfflineBatteryProtocol : IOfflineMouseProtocol
{
    private readonly byte[] _request;
    private readonly IReadOnlyDictionary<int, byte> _constants;
    private readonly int _percent;
    private readonly int _charging;

    private OfflineBatteryProtocol(byte[] request, IReadOnlyDictionary<int, byte> constants, int percent, int charging)
    {
        _request = request;
        _constants = constants;
        _percent = percent;
        _charging = charging;
    }

    internal static OfflineBatteryProtocol Parse(PackJson definition, string id, int major, PackCapabilities capabilities)
    {
        definition.Object("id", "major", "operations");
        definition["id"].Require(id);
        definition["major"].Integer(major, major);
        if (capabilities.BatteryUnit != PackBatteryUnit.Percent || capabilities.Stages is not null ||
            capabilities.CurrentDpi is not null || capabilities.PollingRate)
            throw definition.Error("battery-only");
        var operation = definition["operations"].Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet]
            .Object("request", "response");
        var request = operation["request"].Object("bytes")["bytes"].Array(2, 64).Select(value => value.Byte()).ToArray();
        var response = operation["response"].Object("length", "equals", "fields");
        var length = response["length"].Integer(4, 64);
        var constants = new Dictionary<int, byte>();
        foreach (var check in response["equals"].Array(length - 2, length - 2))
        {
            check.Object("offset", "value");
            if (!constants.TryAdd(check["offset"].Integer(0, length - 1), check["value"].Byte()))
                throw check["offset"].Error("duplicate");
        }
        if (!constants.ContainsKey(0) || !constants.ContainsKey(1)) throw response.Error("report-id-and-command-required");
        int? percent = null, charging = null;
        foreach (var field in response["fields"].Array(2, 2))
        {
            field.Object("name", "offset", "type", "min", "max", "values");
            field["type"].Require("u8");
            var offset = field["offset"].Integer(0, length - 1);
            if (constants.ContainsKey(offset) || percent == offset || charging == offset)
                throw field["offset"].Error("overlap");
            switch (field["name"].Text())
            {
                case "percent" when percent is null:
                    field.Object("name", "offset", "type", "min", "max");
                    field["min"].Integer(0, 0);
                    field["max"].Integer(100, 100);
                    percent = offset;
                    break;
                case "charging" when charging is null:
                    field.Object("name", "offset", "type", "values");
                    var values = field["values"].Array(2, 2);
                    values[0].Integer(0, 0);
                    values[1].Integer(1, 1);
                    charging = offset;
                    break;
                default:
                    throw field["name"].Error("unknown-or-duplicate");
            }
        }
        return new(request, constants, percent!.Value, charging!.Value);
    }

    public byte[] EncodeRequest() => [.. _request];

    public PackMouseState Replay(Func<byte[], byte[]> reply)
    {
        var (percent, charging) = DecodeResponse(reply(EncodeRequest()));
        return new(percent, charging);
    }

    public (int Percent, bool Charging) DecodeResponse(ReadOnlySpan<byte> response)
    {
        // Every byte is either a constant or one of the two non-overlapping u8 fields.
        if (response.Length != _constants.Count + 2) throw new InvalidDataException("response.length");
        foreach (var (index, value) in _constants)
        {
            if (response[index] != value) throw new InvalidDataException($"response.equals[{index}]");
        }
        if (response[_percent] > 100) throw new InvalidDataException("response.percent");
        if (response[_charging] > 1) throw new InvalidDataException("response.charging");
        return (response[_percent], response[_charging] == 1);
    }
}
