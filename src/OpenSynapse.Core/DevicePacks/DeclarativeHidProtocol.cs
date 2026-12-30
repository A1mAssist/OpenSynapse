using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

public sealed class DeclarativeHidProtocol
    : IOfflineMouseProtocol, IOfflineKeyboardProtocol
{
    private readonly BatteryFields? _battery;
    private readonly HidScalarDpi? _dpi;
    private readonly PollingField? _polling;
    private readonly HidDenseDpiTable? _stages;
    private readonly HidReportEncoding? _stageEncoding, _pollingEncoding;

    private DeclarativeHidProtocol(BatteryFields? battery, HidScalarDpi? dpi, PollingField? polling, HidDenseDpiTable? stages,
        HidReportEncoding? stageEncoding, HidReportEncoding? pollingEncoding) =>
        (_battery, _dpi, _polling, _stages, _stageEncoding, _pollingEncoding) = (battery, dpi, polling, stages, stageEncoding, pollingEncoding);

    internal static DeclarativeHidProtocol Parse(PackJson operations, PackCapabilities caps)
    {
        operations.Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.DpiStagesGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        var sharedPolling = caps.PollingRate && caps.Stages is not null && !operations.Has(CapabilityIds.PollingRateGet);
        if (operations.Has(CapabilityIds.BatteryGet) != caps.Battery ||
            operations.Has(CapabilityIds.CurrentDpiGet) != (caps.CurrentDpi is not null) ||
            operations.Has(CapabilityIds.CurrentDpiSet) != caps.EncodeCurrentDpi ||
            operations.Has(CapabilityIds.DpiStagesGet) != (caps.Stages is not null) ||
            operations.Has(CapabilityIds.DpiStagesSet) != caps.CanSwitchStage || caps.WriteTable ||
            operations.Has(CapabilityIds.PollingRateSet) != (caps.PollingRates.Count > 0) ||
            operations.Has(CapabilityIds.PollingRateGet) != (caps.PollingRate && !sharedPolling))
            throw operations.Error("capability-mismatch");
        var battery = caps.Battery ? ParseBattery(operations[CapabilityIds.BatteryGet]) : null;
        return new(battery, caps.CurrentDpi is not null ? HidScalarDpi.Parse(operations, caps) : null,
            caps.PollingRate && !sharedPolling ? PollingField.Parse(operations[CapabilityIds.PollingRateGet]) : null,
            caps.Stages is { } range ? HidDenseDpiTable.Parse(operations[CapabilityIds.DpiStagesGet], range, sharedPolling) : null,
            caps.CanSwitchStage ? HidReportEncoding.Parse(operations[CapabilityIds.DpiStagesSet], null) : null,
            caps.PollingRates.Count > 0 ? HidReportEncoding.Parse(operations[CapabilityIds.PollingRateSet], caps.PollingRates) : null);
    }

    private sealed record PollingField(HidReportSequence Reports, HidByteLookup Field)
    {
        internal static PollingField Parse(PackJson operation)
        {
            var reports = HidReportSequence.Parse(operation.Object("steps", "result")["steps"], false, out var length, out var occupied);
            return new(reports, HidByteLookup.Parse(operation["result"], length, 1, 8000, occupied));
        }

        internal int Read(Func<byte[], byte[]> exchange) =>
            Field.Read(Reports.Run(exchange)) ?? throw new InvalidDataException("response.hz");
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
        var length = report.Length;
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
        var dpi = _dpi?.Read(exchange);
        var stages = _stages?.Read(exchange);
        return new(battery?.Percent, battery?.Charging, stages?.Table, stages?.PollingRate ?? _polling?.Read(exchange), dpi);
    }

    /// <summary>Replays a declared DPI command against in-memory replies; the ACK is not a DPI reading.</summary>
    public void ReplayDpiWrite(Func<byte[], byte[]> exchange, int x, int y) =>
        (_dpi ?? throw new InvalidDataException("current-dpi.set: unsupported-operation")).Write(exchange, x, y);

    internal (int X, int Y)? ReplayDpiRead(Func<byte[], byte[]> exchange) => _dpi?.Read(exchange);

    void IOfflineMouseProtocol.VerifyDpiWrite(PackJson dpi, Func<byte[], byte[]> reply)
    {
        var xy = dpi.Array(2, 2);
        var x = xy[0].Integer(1, 65535);
        var y = xy[1].Integer(1, 65535);
        ReplayDpiWrite(reply, x, y);
        if (ReplayDpiRead(reply) != (x, y)) throw new InvalidDataException("response.dpi-readback");
    }

    byte[][] IOfflineMouseProtocol.Encode(PackJson action, Func<byte[], byte[]> reply) =>
        action.Has("hz") ? EncodePolling(reply, action["hz"].Integer(1, 8000)) :
        action.Has("stage") ? EncodeStage(reply, action["stage"].Byte()) : throw action.Error("unsupported-operation");

    internal byte[][] EncodePolling(Func<byte[], byte[]> exchange, int hz) =>
        (_pollingEncoding ?? throw new InvalidDataException("polling-rate.set: unsupported-operation")).EncodeRate(exchange, hz);

    internal byte[][] EncodeStage(Func<byte[], byte[]> exchange, byte stage)
    {
        var encoder = _stageEncoding ?? throw new InvalidDataException("dpi-stages.set: unsupported-operation");
        var table = Replay(exchange).Stages!;
        if (stage < 1 || stage > table.Stages.Length) throw new ArgumentOutOfRangeException(nameof(stage));
        return encoder.Encode(exchange, _stages!.EncodeStage(stage));
    }

    PackKeyboardState IOfflineKeyboardProtocol.Replay(Func<byte[], byte[]> exchange)
    {
        var state = Replay(exchange);
        return new(Percent: state.BatteryPercent, Charging: state.Charging);
    }

    byte[] IOfflineKeyboardProtocol.Encode(PackJson action, Func<byte[], byte[]> exchange) => throw action.Error("read-only");
}
