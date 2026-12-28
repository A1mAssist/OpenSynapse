using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerBleProtocol30
{
    public static byte[] CreateGetDpi(byte transactionId, byte profileId = 0) =>
        CreateFrame(transactionId, 0x0B, 0x81, param6: profileId);

    public static byte[] CreateSetDpi(byte transactionId, int x, int y, byte profileId = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(x, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(y, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, ushort.MaxValue);

        var payload = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)x);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)y);
        return CreateFrame(transactionId, 0x0B, 0x01, param6: profileId, payload: payload);
    }

    public static byte[] CreateGetDpiStages(byte transactionId, byte profileId = 0) =>
        CreateFrame(transactionId, 0x0B, 0x84, param6: profileId);

    public static RazerBleDpiStages ReadDpiStages(RazerBleResponse response)
    {
        var payload = response.Payload.ToArray();
        if (payload.Length < 2)
        {
            throw new InvalidOperationException(
                $"Protocol 30 DPI stage reply carried {payload.Length} bytes, expected at least 2.");
        }

        var count = (int)payload[1];
        if (count is < 1 or > 5 || payload[0] < 1 || payload[0] > count || payload.Length < 2 + count * 7)
            throw new InvalidOperationException("Protocol 30 DPI stage reply contained an invalid header or incomplete table: " +
                $"header={response.HeaderLength} bytes={payload.Length} active={payload[0]} count={count}.");
        var stages = new List<RazerBleDpiStage>(count);
        for (var offset = 2; offset + 7 <= payload.Length && stages.Count < count; offset += 7)
        {
            // GET records are one-based; ordinary SET records are zero-based.
            if (payload[offset] != stages.Count + 1)
                throw new InvalidOperationException(
                    "Protocol 30 DPI stage reply contained nonconsecutive or out-of-range stage numbers.");
            stages.Add(new RazerBleDpiStage(
                (byte)(stages.Count + 1),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + 1)),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + 3)),
                BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset + 5))));
        }

        if (stages.Count == 0)
        {
            throw new InvalidOperationException("Protocol 30 DPI stage reply contained no stages.");
        }

        return new RazerBleDpiStages(payload[0], stages);
    }

    public static byte[] CreateSetDpiStages(
        byte transactionId,
        byte profileId,
        RazerBleDpiStages state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stages.Count is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "DPI stages must contain 1-5 entries.");
        }
        if (state.ActiveStage < 1 || state.ActiveStage > state.Stages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "The active DPI stage is outside the stage list.");
        }

        // The middleware writes a 2-byte header, 7 bytes per stage and one reserved byte.
        var payload = new byte[state.Stages.Count * 7 + 3];
        payload[0] = state.ActiveStage;
        payload[1] = (byte)state.Stages.Count;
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

            var offset = 2 + index * 7;
            payload[offset] = (byte)index;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 1), (ushort)stage.X);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 3), (ushort)stage.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 5), (ushort)stage.Z);
        }

        return CreateFrame(transactionId, 0x0B, 0x04, param6: profileId, payload: payload);
    }

    public static (int X, int Y, int Z) ReadDpi(RazerBleResponse response)
    {
        if (response.Payload.Count < 6)
        {
            throw new InvalidOperationException($"Protocol 30 DPI reply carried {response.Payload.Count} bytes, expected 6.");
        }

        var payload = response.Payload.ToArray();
        return (
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(0)),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2)),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4)));
    }
}
