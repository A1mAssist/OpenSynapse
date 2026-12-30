using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

public sealed class DeclarativeHidProtocol
    : IOfflineMouseProtocol, IOfflineKeyboardProtocol
{
    private readonly BatteryFields? _battery;
    private readonly HidScalarDpi? _dpi;

    private DeclarativeHidProtocol(BatteryFields? battery, HidScalarDpi? dpi) => (_battery, _dpi) = (battery, dpi);

    internal static DeclarativeHidProtocol Parse(PackJson operations, PackCapabilities caps)
    {
        operations.Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet);
        if (operations.Has(CapabilityIds.BatteryGet) != caps.Battery ||
            operations.Has(CapabilityIds.CurrentDpiGet) != (caps.CurrentDpi is not null) ||
            operations.Has(CapabilityIds.CurrentDpiSet) != caps.EncodeCurrentDpi)
            throw operations.Error("capability-mismatch");
        var battery = caps.Battery ? ParseBattery(operations[CapabilityIds.BatteryGet]) : null;
        return new(battery, caps.CurrentDpi is not null ? HidScalarDpi.Parse(operations, caps) : null);
    }

    private sealed record BatteryFields(HidReportExchange Report, int Percent, int Charging)
    {
        internal (int Percent, bool Charging) Read(Func<byte[], byte[]> exchange)
        {
            var data = Report.Run(exchange);
            if (data[Percent] > 100) throw new InvalidDataException("response.percent");
            if (data[Charging] > 1) throw new InvalidDataException("response.charging");
            return (data[Percent], data[Charging] == 1);
        }
    }

    private static BatteryFields ParseBattery(PackJson operation)
    {
        operation.Object("request", "response");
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
        var battery = _battery?.Read(exchange);
        return new(battery?.Percent, battery?.Charging, CurrentDpi: _dpi?.Read(exchange));
    }

    /// <summary>Replays a declared DPI command against in-memory replies; the ACK is not a DPI reading.</summary>
    public void ReplayDpiWrite(Func<byte[], byte[]> exchange, int x, int y) =>
        (_dpi ?? throw new InvalidDataException("current-dpi.set: unsupported-operation")).Write(exchange, x, y);

    PackKeyboardState IOfflineKeyboardProtocol.Replay(Func<byte[], byte[]> exchange)
    {
        var state = Replay(exchange);
        return new(Percent: state.BatteryPercent, Charging: state.Charging);
    }

    byte[] IOfflineKeyboardProtocol.Encode(PackJson action, Func<byte[], byte[]> exchange) => throw action.Error("read-only");
}
