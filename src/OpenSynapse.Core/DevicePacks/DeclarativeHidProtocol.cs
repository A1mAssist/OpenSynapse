using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Pack grammars compile to the same immutable sequence. Only the caller can supply a transport.
public sealed class DeclarativeHidProtocol : IOfflineMouseProtocol
{
    internal (int Offset, Func<byte, bool> Accepts)? Address { get; init; }
    internal HidReportSequence Read { get; }
    internal Func<string, string>? ResponseError { get; init; }
    internal Func<PackJson, HidReportEncoding>? KeyboardWrite { get; init; }
    internal Func<Func<byte[], byte[]>, ushort, ushort, byte[][]>? DpiEncoding { get; init; }
    internal PackDpiLimits? DpiRange { get; init; }
    internal Func<PackStageTable, byte, byte[]>? TableEncoding { get; init; }
    internal HidReportEncoding? StageEncoding { get; init; }
    internal HidReportEncoding? PollingEncoding { get; init; }
    internal HidDenseDpiTable? Stages { get; init; }
    internal PackDpiRange? StageRange { get; init; }
    internal HidDpiOperation? Dpi { get; init; }
    internal bool CanReplayDpiWrite => Dpi?.CanWrite == true;

    internal DeclarativeHidProtocol(HidReportSequence read) => Read = read;

    internal static DeclarativeHidProtocol Compile(PackJson operations, PackCapabilities caps)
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
        var battery = caps.Battery ? HidBatteryFields.ParseOperation(operations[CapabilityIds.BatteryGet]) : null;
        var dpi = caps.CurrentDpi is not null ? HidDpiOperation.ParseScalar(operations, caps) : null;
        var stages = caps.Stages is { } range ? HidDenseDpiTable.Parse(operations[CapabilityIds.DpiStagesGet], range, sharedPolling) : null;
        var polling = caps.PollingRate && !sharedPolling ? Polling(operations[CapabilityIds.PollingRateGet]) : null;
        return new(HidReportSequence.Join(battery?.Read, dpi?.Read, stages?.Compile(), polling))
        {
            Dpi = dpi, Stages = stages, StageRange = caps.Stages,
            StageEncoding = caps.CanSwitchStage ? HidReportEncoding.Parse(operations[CapabilityIds.DpiStagesSet], null) : null,
            PollingEncoding = caps.PollingRates.Count > 0 ? HidReportEncoding.Parse(operations[CapabilityIds.PollingRateSet], caps.PollingRates) : null,
        };
    }

    private static HidReportSequence Polling(PackJson operation)
    {
        var reports = HidReportSequence.Parse(operation.Object("steps", "result")["steps"], false, out var length, out var occupied);
        var field = HidByteLookup.Parse(operation["result"], length, 1, 8000, occupied);
        return reports.OnResult((state, frame) => state.Mouse = state.Mouse with
        {
            PollingRate = field.Read(frame) ?? throw new InvalidDataException("response.hz"),
        });
    }

    internal HidReportState Execute(Func<byte[], byte[]> exchange) => Read.Run(exchange, responseError: ResponseError);
    public PackMouseState Replay(Func<byte[], byte[]> exchange) => Execute(exchange).Mouse;

    public PackMouseState ReplayAt(byte address, Func<byte[], byte[]> reply)
    {
        if (Address is not { } slot || !slot.Accepts(address)) throw new ArgumentOutOfRangeException(nameof(address));
        return Read.Run(reply, responseError: ResponseError, address: (slot.Offset, address)).Mouse;
    }

    /// <summary>Replays a declared DPI command against in-memory replies; the ACK is not a DPI reading.</summary>
    public void ReplayDpiWrite(Func<byte[], byte[]> exchange, int x, int y) =>
        (Dpi ?? throw new InvalidDataException("current-dpi.set: unsupported-operation")).Write(exchange, x, y);

    internal (int X, int Y)? ReplayDpiRead(Func<byte[], byte[]> exchange) => Dpi?.Read.Run(exchange).Mouse.CurrentDpi;

    internal void VerifyDpiWrite(PackJson dpi, Func<byte[], byte[]> reply)
    {
        if (!CanReplayDpiWrite) throw dpi.Error("unsupported-operation");
        var xy = dpi.Array(2, 2);
        var x = xy[0].Integer(1, 65535);
        var y = xy[1].Integer(1, 65535);
        ReplayDpiWrite(reply, x, y);
        if (ReplayDpiRead(reply) != (x, y)) throw new InvalidDataException("response.dpi-readback");
    }

    internal byte[][] Encode(PackJson action, Func<byte[], byte[]> reply, bool keyboard)
    {
        if (keyboard) return (KeyboardWrite ?? throw action.Error("read-only"))(action).Encode(reply, 0);
        action.Object("dpi", "hz", "stage");
        if (action.Element.EnumerateObject().Count() != 1) throw action.Error("one-operation");
        if (action.Has("dpi") && DpiEncoding is not null)
        {
            var xy = action["dpi"].Array(2, 2);
            return EncodeDpi(reply, xy[0].Integer(1, 65535), xy[1].Integer(1, 65535));
        }
        if (action.Has("hz") && PollingEncoding is not null) return EncodeRate(reply, action["hz"].Integer(1, 8000));
        if (action.Has("stage") && (StageEncoding is not null || TableEncoding is not null)) return EncodeStage(Replay(reply).Stages!, action["stage"].Byte(), reply);
        throw action.Error("unsupported-operation");
    }

    public byte[][] EncodeDpi(Func<byte[], byte[]> exchange, int x, int y)
    {
        if (DpiEncoding is null || !DpiRange!.Accepts(x, y)) throw new ArgumentOutOfRangeException(nameof(x));
        return DpiEncoding(exchange, checked((ushort)x), checked((ushort)y));
    }

    public byte[][] EncodeRate(Func<byte[], byte[]> exchange, int hz) =>
        (PollingEncoding ?? throw new ArgumentOutOfRangeException(nameof(hz))).EncodeRate(exchange, hz);

    public byte[][] EncodeStage(PackStageTable table, byte stage, Func<byte[], byte[]> exchange)
    {
        if (StageRange is null || !table.Fits(StageRange, TableEncoding is not null) || stage < 1 || stage > table.Stages.Length)
            throw new ArgumentOutOfRangeException(nameof(stage));
        if (TableEncoding is not null) return [TableEncoding(table, stage)];
        if (StageEncoding is null) throw new ArgumentOutOfRangeException(nameof(stage));
        return StageEncoding.Encode(exchange, Stages!.EncodeStage(stage));
    }
}
