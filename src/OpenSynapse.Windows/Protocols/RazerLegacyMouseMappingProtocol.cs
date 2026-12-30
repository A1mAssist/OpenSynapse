using static OpenSynapse.Windows.Protocols.RazerLegacyMouseWire;
using System.Buffers.Binary;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Macros;

namespace OpenSynapse.Windows.Protocols;

// Synapse 2 driver mappings; P2 firmware arming stays in its product adapter.
public sealed class RazerLegacyMouseMappingProtocol
{
    public const byte PreservedNativeFunction = 0xFE;
    internal static int RecordLength => RazerLegacyMappingTableProtocol.RecordLength;
    internal static uint Notify => Record.Notify;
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
        var action = Read(record, Record.Action);
        var type = Read(record, Record.Type);
        if (type == Record.Default) return DefaultAssignment(button);
        if (type == Record.Disabled || (type == Record.Button && action == Record.ButtonOff))
            return new(button, 0, RazerHidMappingFunctions.Off, []);
        if (type == Record.Button)
        {
            if (Record.ButtonDpi.TryGetValue(action, out var dpi)) return new(button, 0, RazerHidMappingFunctions.Dpi, [dpi]);
            if (action == Record.DoubleClick) return new(button, 0, RazerHidMappingFunctions.DoubleClick, [1]);
            if (Record.Buttons.TryGetValue(action, out var code)) return new(button, 0, RazerHidMappingFunctions.ButtonCode, [code]);
        }
        else if (type == Record.Dpi && Record.DpiActions.TryGetValue(action, out var mode))
            return new(button, 0, RazerHidMappingFunctions.Dpi, [mode]);
        else if (type == Record.Keyboard)
        {
            var scan = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(Record.Scan));
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(Record.Flags));
            var modifiers = Read(record, Record.Modifiers);
            if ((flags == 0 || flags == Record.ExtendedFlag) && modifiers <= byte.MaxValue &&
                RazerHidUsageMapping.TryGetUsage(scan | (flags == Record.ExtendedFlag ? Record.ExtendedPrefix : 0), out var usage))
                return new(button, 0, RazerHidMappingFunctions.KeyCode, [(byte)modifiers, usage]);
        }
        return null;
    }

    internal byte[] Source(byte button, uint? mappingType = null, uint modifier = 0)
    {
        ValidateInput(button, 0);
        var input = Product.Inputs.Single(input => input.ButtonId == button);
        return RazerLegacyMappingTableProtocol.CreateRecord(ProductId, input.InputType, input.InputCode, mappingType ?? Record.Default, modifier);
    }

    internal byte[] Armed(byte button) => Source(button, Record.Disabled, Notify);

    internal bool UsesNativeDpi(RazerHidButtonAssignment assignment) =>
        assignment.FunctionId == RazerHidMappingFunctions.Dpi && assignment.Data.Count == 1;

    internal byte[] ManagedRecord(RazerHidButtonAssignment assignment)
    {
        ValidateAssignment(assignment);
        if (!UsesNativeDpi(assignment)) return Armed(assignment.ButtonId);
        var record = Source(assignment.ButtonId, Record.Dpi, Notify);
        Write(record, Record.Action, Record.NativeDpi[assignment.Data[0]]);
        return record;
    }

    internal bool IsManagedRecord(byte[] record, byte button)
    {
        if (record.AsSpan().SequenceEqual(Armed(button))) return true;
        foreach (var action in Record.NativeDpi.Keys)
            if (record.AsSpan().SequenceEqual(ManagedRecord(new(button, 0, RazerHidMappingFunctions.Dpi, [action])))) return true;
        return false;
    }

    internal bool TryGetButton(ReadOnlySpan<byte> record, out byte button)
    {
        button = 0;
        if (record.Length != RecordLength || (Read(record, Record.Product) != 0 && Read(record, Record.Product) != ProductId)) return false;
        var type = Read(record, Record.Input);
        var code = Read(record, Record.Code);
        var input = Product.Inputs.FirstOrDefault(input => input.InputType == type && input.InputCode == code);
        button = input?.ButtonId ?? 0;
        return button != 0 && (Read(record, Record.Modifier) & Record.LayerMask) == 0;
    }

    internal IReadOnlyList<BladeMappingInputEvent> ParseInput(ReadOnlyMemory<byte> memory)
    {
        var frame = memory.Span;
        if (frame.Length != RecordLength) throw new InvalidDataException(
            "A legacy mouse input notification must be 64 bytes.");
        if (Read(frame, Record.Type) != Record.Event) return [];
        Span<byte> source = stackalloc byte[RecordLength];
        frame.CopyTo(source);
        // rzudd adds the break flag to Keyboard/DKM notifications, never to stored mapping sources.
        if (Record.BreakInputs.Contains(Read(frame, Record.Input)))
            Write(source, Record.Code, Read(frame, Record.Code) & ~Record.Break);
        if (!TryGetButton(source, out var button)) return [];
        var state = Read(frame, Record.Modifier) & (Record.Down | Record.Up);
        return state switch
        {
            var value when value == Record.Down => [new(BladeMappingInputKind.MouseButton, button, true)],
            var value when value == Record.Up => [new(BladeMappingInputKind.MouseButton, button, false)],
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
}
