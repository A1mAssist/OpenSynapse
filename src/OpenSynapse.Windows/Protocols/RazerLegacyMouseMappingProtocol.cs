using System.Buffers.Binary;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Macros;

namespace OpenSynapse.Windows.Protocols;

// Synapse 2 driver mappings; P2 firmware arming stays in its product adapter.
public sealed class RazerLegacyMouseMappingProtocol
{
    public const byte PreservedNativeFunction = 0xFE;
    internal const int RecordLength = RazerLegacyMappingTableProtocol.RecordLength;
    internal const uint Notify = 0x18000000;
    private static readonly IReadOnlyDictionary<ushort, RazerLegacyMouseMappingProtocol> Protocols =
        RazerLegacyMouseMappingCatalog.Products.ToDictionary(product => product.ProductId, product => new RazerLegacyMouseMappingProtocol(product));
    public RazerLegacyMouseMappingProduct Product { get; }
    public ushort ProductId => Product.ProductId;
    public IReadOnlyList<byte> ButtonIds { get; }
    internal RazerLegacyMappingTableProtocol Table { get; }

    private RazerLegacyMouseMappingProtocol(RazerLegacyMouseMappingProduct product)
    {
        Product = product;
        ButtonIds = product.Inputs.Select(input => input.ButtonId).ToArray();
        Table = new(ButtonIds, TryGetButton, button => Source(button), IsManagedRecord);
    }

    public static RazerLegacyMouseMappingProtocol ForProduct(ushort productId) =>
        Protocols.TryGetValue(productId, out var protocol) ? protocol :
            throw new ArgumentOutOfRangeException(nameof(productId), "This product has no verified legacy mouse source catalog.");

    public void ValidateInput(byte button, byte mode)
    {
        if (!ButtonIds.Contains(button)) throw new ArgumentOutOfRangeException(nameof(button));
        if (mode != 0) throw new NotSupportedException(
            "Legacy mice have one mapping layer; HyperShift is not supported.");
    }

    public RazerHidButtonAssignment DefaultAssignment(byte button, byte mode = 0)
    {
        ValidateInput(button, mode);
        var input = Product.Inputs.Single(input => input.ButtonId == button);
        return new(button, mode, input.DefaultFunctionId, input.DefaultData.ToArray());
    }

    public bool IsSupportedAction(byte function, IReadOnlyList<byte> data) => function switch
    {
        RazerHidMappingFunctions.ModeButtonkey => false,
        RazerHidMappingFunctions.Dpi => data.Count == 1 && data[0] is 1 or 2 or 6 or 7 ||
            Product.SupportsDpiClutch && data.Count == 5 && data[0] == 5 && (data[1] != 0 || data[2] != 0) && (data[3] != 0 || data[4] != 0),
        RazerHidMappingFunctions.TurboModeKey => data.Count == 4 && (data[2] != 0 || data[3] != 0) &&
            RazerKeypadInputCatalog.IsSupportedAction(RazerHidMappingFunctions.KeyCode, [data[0], data[1]]),
        RazerHidMappingFunctions.TurboModeButton => data.Count == 3 && (data[1] != 0 || data[2] != 0) &&
            RazerKeypadInputCatalog.IsSupportedAction(RazerHidMappingFunctions.ButtonCode, [data[0]]),
        _ => RazerKeypadInputCatalog.IsSupportedAction(function, data),
    };

    internal void ValidateAssignment(RazerHidButtonAssignment assignment)
    {
        if (!ButtonIds.Contains(assignment.ButtonId))
            throw new NotSupportedException($"The legacy mouse has no mapping input 0x{assignment.ButtonId:X2}.");
        ValidateInput(assignment.ButtonId, assignment.Mode);
        if (!IsSupportedAction(assignment.FunctionId, assignment.Data))
            throw new NotSupportedException($"Unsupported legacy mouse action 0x{assignment.FunctionId:X2}.");
        if (assignment.FunctionId == RazerHidMappingFunctions.Dpi && assignment.Data.Count == 5 &&
            ((assignment.Data[1] << 8 | assignment.Data[2]) > Product.MaximumDpi || (assignment.Data[3] << 8 | assignment.Data[4]) > Product.MaximumDpi))
            throw new NotSupportedException($"{Product.Name} DPI clutch cannot exceed {Product.MaximumDpi} DPI.");
    }

    public RazerHidButtonAssignment? DecodeNative(IReadOnlyList<byte> data)
    {
        var record = data.ToArray();
        if (!TryGetButton(record, out var button)) return null;
        var action = Read(record, 32);
        switch (Read(record, 8))
        {
            case 15: return DefaultAssignment(button);
            case 0: return new(button, 0, RazerHidMappingFunctions.Off, []);
            case 1:
                if (action == 0) return new(button, 0, RazerHidMappingFunctions.Off, []);
                if (action is 9 or 10) return new(button, 0, RazerHidMappingFunctions.Dpi, [(byte)(action == 9 ? 1 : 2)]);
                if (action == 11) return new(button, 0, RazerHidMappingFunctions.DoubleClick, [1]);
                if (action is >= 1 and <= 7) return new(button, 0, RazerHidMappingFunctions.ButtonCode,
                    [(byte)(action switch { 4 => 5u, 5 => 4u, 6 => 9u, 7 => 10u, _ => action })]);
                break;
            case 4:
                if (action is 1 or 2 or 11 or 12) return new(button, 0, RazerHidMappingFunctions.Dpi,
                    [(byte)(action switch { 11 => 6u, 12 => 7u, _ => action })]);
                break;
            case 5:
                var scan = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(32));
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(34));
                var modifiers = Read(record, 36);
                if (flags is 0 or 2 && modifiers <= byte.MaxValue &&
                    RazerHidUsageMapping.TryGetUsage(scan | (flags == 2 ? 0xE000 : 0), out var usage))
                    return new(button, 0, RazerHidMappingFunctions.KeyCode, [(byte)modifiers, usage]);
                break;
        }
        return null;
    }

    internal byte[] Source(byte button, uint mappingType = 15, uint modifier = 0)
    {
        ValidateInput(button, 0);
        var input = Product.Inputs.Single(input => input.ButtonId == button);
        return RazerLegacyMappingTableProtocol.CreateRecord(ProductId, input.InputType, input.InputCode, mappingType, modifier);
    }

    internal byte[] Armed(byte button) => Source(button, 0, Notify);

    internal bool UsesNativeDpi(RazerHidButtonAssignment assignment) =>
        assignment.FunctionId == RazerHidMappingFunctions.Dpi && assignment.Data.Count == 1;

    internal byte[] ManagedRecord(RazerHidButtonAssignment assignment)
    {
        ValidateAssignment(assignment);
        if (!UsesNativeDpi(assignment)) return Armed(assignment.ButtonId);
        var record = Source(assignment.ButtonId, 4, Notify);
        Write(record, 32, assignment.Data[0] switch { 6 => 11u, 7 => 12u, var action => action });
        return record;
    }

    internal bool IsManagedRecord(byte[] record, byte button)
    {
        if (record.AsSpan().SequenceEqual(Armed(button))) return true;
        foreach (var action in new byte[] { 1, 2, 6, 7 })
            if (record.AsSpan().SequenceEqual(ManagedRecord(new(button, 0, RazerHidMappingFunctions.Dpi, [action])))) return true;
        return false;
    }

    internal bool TryGetButton(ReadOnlySpan<byte> record, out byte button)
    {
        button = 0;
        if (record.Length != RecordLength || (Read(record, 0) != 0 && Read(record, 0) != ProductId)) return false;
        var type = Read(record, 4);
        var code = Read(record, 12);
        var input = Product.Inputs.FirstOrDefault(input => input.InputType == type && input.InputCode == code);
        button = input?.ButtonId ?? 0;
        return button != 0 && (Read(record, 16) & 0x07FFFFFF) == 0;
    }

    internal IReadOnlyList<BladeMappingInputEvent> ParseInput(ReadOnlyMemory<byte> memory)
    {
        var frame = memory.Span;
        if (frame.Length != RecordLength) throw new InvalidDataException(
            "A legacy mouse input notification must be 64 bytes.");
        if (Read(frame, 8) != 0x8000000D) return [];
        Span<byte> source = stackalloc byte[RecordLength];
        frame.CopyTo(source);
        // rzudd adds the break flag to Keyboard/DKM notifications, never to stored mapping sources.
        if (Read(frame, 4) is 2 or 5) Write(source, 12, Read(frame, 12) & ~0x00010000u);
        if (!TryGetButton(source, out var button)) return [];
        var state = Read(frame, 16) & 0xC0000000;
        return state switch
        {
            0x40000000 => [new(BladeMappingInputKind.MouseButton, button, true)],
            0x80000000 => [new(BladeMappingInputKind.MouseButton, button, false)],
            _ => [],
        };
    }

    internal byte[] GetMappingsRequest() => RazerLegacyMappingTableProtocol.GetMappingsRequest();

    internal IReadOnlyList<byte[]> ParseMappings(ReadOnlySpan<byte> reply)
        => RazerLegacyMappingTableProtocol.ParseMappings(reply);

    internal byte[] SetMappingsRequest(IReadOnlyList<byte[]> records)
        => RazerLegacyMappingTableProtocol.SetMappingsRequest(records);

    internal byte[] Find(IReadOnlyList<byte[]> records, byte button)
        => Table.Find(records, button);

    internal string EncodeSnapshot(IReadOnlyList<byte[]> records) => Table.EncodeSnapshot(records);

    internal IReadOnlyList<byte[]> DecodeSnapshot(string snapshot) => Table.DecodeSnapshot(snapshot);

    internal string EncodeOwnedMappings(IReadOnlyList<byte[]> records) => Table.EncodeOwnedMappings(records);

    internal IReadOnlyList<byte[]> DecodeOwnedMappings(string snapshot) => Table.DecodeOwnedMappings(snapshot);

    internal void CheckStatus(ReadOnlySpan<byte> reply)
        => RazerRzUddProtocol.CheckStatus(reply, Product.Name);

    private static uint Read(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static void Write(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
}
