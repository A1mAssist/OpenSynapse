using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerBleProtocol30
{
    public static byte[] CreateGetDpi(byte transactionId, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetDpi), param6: profileId);

    public static byte[] CreateSetDpi(byte transactionId, int x, int y, byte profileId = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(x, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(y, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, ushort.MaxValue);

        var layout = Wire.Dpi;
        var payload = new byte[layout.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(layout["x"]), (ushort)x);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(layout["y"]), (ushort)y);
        return CreateCommand(transactionId, nameof(CreateSetDpi), param6: profileId, payload: payload);
    }

    public static byte[] CreateGetDpiStages(byte transactionId, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetDpiStages), param6: profileId);

    public static RazerBleDpiStages ReadDpiStages(RazerBleResponse response)
    {
        var payload = response.Payload.ToArray();
        var header = Wire.StageHeader;
        var record = Wire.StageRecord;
        if (payload.Length < header.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 DPI stage reply carried {payload.Length} bytes, expected at least {header.Length}.");
        }

        var count = (int)payload[header["count"]];
        var active = payload[header["active"]] - Wire.ActiveIndexBase + 1;
        if (count < Wire.MinStages || count > Wire.MaxStages || active < 1 || active > count ||
            payload.Length < header.Length + count * record.Length)
            throw new InvalidOperationException("Protocol 30 DPI stage reply contained an invalid header or incomplete table: " +
                $"header={response.HeaderLength} bytes={payload.Length} active={active} count={count}.");
        var stages = new List<RazerBleDpiStage>(count);
        for (var offset = header.Length; stages.Count < count; offset += record.Length)
        {
            // GET records are one-based; ordinary SET records are zero-based.
            if (payload[offset + record["index"]] != stages.Count + Wire.ReadIndexBase)
                throw new InvalidOperationException(
                    "Protocol 30 DPI stage reply contained nonconsecutive or out-of-range stage numbers.");
            stages.Add(new RazerBleDpiStage(
                (byte)(stages.Count + 1),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + record["x"])),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + record["y"])),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + record["z"]))));
        }

        return new RazerBleDpiStages((byte)active, stages);
    }

    public static byte[] CreateSetDpiStages(
        byte transactionId,
        byte profileId,
        RazerBleDpiStages state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stages.Count < Wire.MinStages || state.Stages.Count > Wire.MaxStages)
        {
            throw new ArgumentOutOfRangeException(nameof(state), $"DPI stages must contain {Wire.MinStages}-{Wire.MaxStages} entries.");
        }
        if (state.ActiveStage < 1 || state.ActiveStage > state.Stages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "The active DPI stage is outside the stage list.");
        }

        var header = Wire.StageHeader;
        var record = Wire.StageRecord;
        var payload = new byte[header.Length + state.Stages.Count * record.Length + Wire.StageTrailer];
        payload[header["active"]] = (byte)(state.ActiveStage - 1 + Wire.ActiveIndexBase);
        payload[header["count"]] = (byte)state.Stages.Count;
        for (var index = 0; index < state.Stages.Count; index++)
        {
            var stage = state.Stages[index];
            if (stage.Index != index + 1)
                throw new ArgumentOutOfRangeException(nameof(state),
                    "DPI stages must use consecutive one-based indices.");
            if (stage.X is < 0 or > ushort.MaxValue || stage.Y is < 0 or > ushort.MaxValue ||
                stage.Z is < 0 or > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(state), "DPI stage values must fit in 16 bits.");
            }

            var offset = header.Length + index * record.Length;
            payload[offset + record["index"]] = (byte)(index + Wire.WriteIndexBase);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + record["x"]), (ushort)stage.X);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + record["y"]), (ushort)stage.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + record["z"]), (ushort)stage.Z);
        }

        return CreateCommand(transactionId, nameof(CreateSetDpiStages), param6: profileId, payload: payload);
    }

    public static (int X, int Y, int Z) ReadDpi(RazerBleResponse response)
    {
        var layout = Wire.Dpi;
        if (response.Payload.Count < layout.Length)
        {
            throw new InvalidOperationException($"Protocol 30 DPI reply carried {response.Payload.Count} bytes, expected {layout.Length}.");
        }

        var payload = response.Payload.ToArray();
        return (
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(layout["x"])),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(layout["y"])),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(layout["z"])));
    }
}
