using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class DeclarativeHidProtocol(HidReportExchange battery, int percent, int charging)
    : IOfflineMouseProtocol, IOfflineKeyboardProtocol
{
    internal static DeclarativeHidProtocol Parse(PackJson definition, string id, int major, PackJson caps)
    {
        definition.Object("schema", "id", "major", "operations")["schema"].Require("hid-report-v1");
        definition["id"].Require(id);
        definition["major"].Integer(1, 1);
        if (major != 1) throw definition["major"].Error("manifest-version-mismatch");
        caps.Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        var operation = definition["operations"].Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet]
            .Object("request", "response");
        var response = operation["response"].Object("length", "equals", "checksum", "fields");
        var occupied = new HashSet<int>();
        var report = HidReportExchange.Parse(operation["request"], response, occupied);
        var length = response["length"].Integer(1, 64);
        int? percent = null, charging = null;
        foreach (var field in response["fields"].Array(2, 2))
        {
            field.Object("name", "offset", "type", "min", "max", "values")["type"].Require("u8");
            var offset = field["offset"].Integer(0, length - 1);
            if (!occupied.Add(offset)) throw field["offset"].Error("overlap");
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
        return new(report, percent!.Value, charging!.Value);
    }

    public PackMouseState Replay(Func<byte[], byte[]> exchange)
    {
        var data = battery.Run(exchange);
        if (data[percent] > 100) throw new InvalidDataException("response.percent");
        if (data[charging] > 1) throw new InvalidDataException("response.charging");
        return new(data[percent], data[charging] == 1);
    }

    PackKeyboardState IOfflineKeyboardProtocol.Replay(Func<byte[], byte[]> exchange)
    {
        var state = Replay(exchange);
        return new(Percent: state.BatteryPercent, Charging: state.Charging);
    }

    byte[] IOfflineKeyboardProtocol.Encode(PackJson action, Func<byte[], byte[]> exchange) => throw action.Error("read-only");
}
