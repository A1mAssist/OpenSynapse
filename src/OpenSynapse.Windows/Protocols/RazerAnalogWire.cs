using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerAnalogWire
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-analog").Object(
        "commands", "readLimit", "joystickKeys", "thresholdUnitsPerMillimeter", "bottomUnitsPerMillimeter", "depth", "depthV1");
    private static readonly PackJson Commands = Definition["commands"].Object(
        "actuation", "rapidTrigger", "modTap", "continuous", "bottomZone", "reportMode", "killSwitch",
        "snapTap", "interrupt", "joystickReport", "joystickMapping");
    internal static readonly RazerAnalogCommand Actuation = new(Commands["actuation"], 2, 1, 2, 2);
    internal static readonly RazerAnalogCommand RapidTrigger = new(Commands["rapidTrigger"], 2, 1, 1, 2, 2);
    internal static readonly RazerAnalogCommand ModTap = new(Commands["modTap"], 1, 1, 1, 1, 1);
    internal static readonly RazerAnalogCommand Continuous = new(Commands["continuous"], 2);
    internal static readonly RazerAnalogCommand BottomZone = new(Commands["bottomZone"], 2);
    internal static readonly RazerAnalogCommand ReportMode = new(Commands["reportMode"], 1);
    internal static readonly RazerAnalogCommand KillSwitch = new(Commands["killSwitch"], 4);
    internal static readonly RazerAnalogCommand SnapTap = new(Commands["snapTap"], 3, 1, 1, 1);
    internal static readonly RazerAnalogCommand Interrupt = new(Commands["interrupt"], 3, 1);
    internal static readonly RazerAnalogCommand JoystickReport = new(Commands["joystickReport"], 1);
    internal static readonly RazerAnalogCommand JoystickMapping = new(Commands["joystickMapping"], 2);

    // Firmware 02A7 times out on a full read. The write batch is unaffected.
    private static readonly PackJson Limit = Definition["readLimit"].Object("product", "keys");
    private static readonly ushort LimitedProduct = Limit["product"].HexId();
    private static readonly int ReadLimit = Limit["keys"].Integer(1, Math.Min(Actuation.MaxRows, RapidTrigger.MaxRows));
    internal static int ReadBatch(ushort productId, RazerAnalogCommand command) =>
        productId == LimitedProduct ? ReadLimit : command.MaxRows;
}

/// <summary>
/// One get/set pair. The declared size caps the complete table; variable-length commands send only
/// the selected records, while Snap Tap and interrupt commands send the entire zero-padded table.
/// </summary>
internal sealed class RazerAnalogCommand
{
    private readonly HidFeatureCommand _get, _set;
    private readonly bool _variableLength;
    internal int[] Header { get; }
    internal int[] Row { get; }
    internal int Stride { get; }
    internal int MaxRows { get; }
    internal int Capacity => _get.Size;

    internal RazerAnalogCommand(PackJson spec, int headerLength, params int[] widths)
    {
        spec.Object("get", "set", "headerOffsets", "recordOffsets", "variableLength");
        _get = HidFeatureCommand.Parse(spec["get"]);
        _set = HidFeatureCommand.Parse(spec["set"]);
        if (_get.Size != _set.Size || _get.Size < headerLength) throw spec.Error("command-size");
        Header = spec["headerOffsets"].Array(headerLength, headerLength).Select(x => x.Integer(0, headerLength - 1)).ToArray();
        if (Header.Distinct().Count() != headerLength) throw spec.Error("overlapping-header");
        Stride = widths.Sum();
        if (Stride == 0)
        {
            if (headerLength != Capacity || spec.Has("recordOffsets") || spec.Has("variableLength"))
                throw spec.Error("unexpected-records");
            Row = [];
            return;
        }

        _variableLength = spec["variableLength"].Boolean();
        MaxRows = (Capacity - headerLength) / Stride;
        if (MaxRows == 0 || headerLength + MaxRows * Stride != Capacity) throw spec.Error("record-size");
        var fields = spec["recordOffsets"].Array(widths.Length, widths.Length);
        var used = new HashSet<int>();
        Row = new int[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            Row[i] = fields[i].Integer(0, Stride - widths[i]);
            if (!Enumerable.Range(Row[i], widths[i]).All(used.Add)) throw fields[i].Error("overlap");
        }
    }

    internal byte[] Payload(ReadOnlySpan<byte> header, int count = 0)
    {
        if ((uint)count > MaxRows) throw new ArgumentOutOfRangeException(nameof(count));
        var payload = new byte[_variableLength ? Header.Length + count * Stride : Capacity];
        for (var index = 0; index < header.Length; index++) payload[Header[index]] = header[index];
        return payload;
    }

    internal int Offset(int index) => Header.Length + index * Stride;

    internal byte[] Get(byte transaction, ReadOnlySpan<byte> header = default) => Request(transaction, false, Payload(header));
    internal byte[] Set(byte transaction, ReadOnlySpan<byte> header) => Request(transaction, true, Payload(header));

    internal byte[] Request(byte transaction, bool write, ReadOnlySpan<byte> payload)
    {
        var command = write ? _set : _get;
        return RazerFeatureReport.CreateRequest(transaction, checked((byte)payload.Length), command.Class, command.Id, payload);
    }

    internal ReadOnlySpan<byte> Read(ReadOnlySpan<byte> response)
    {
        var data = RazerHidStandardProtocol.Arguments(response, (byte)Header.Length);
        if (_variableLength && (data.Length - Header.Length) % Stride != 0)
            throw new InvalidDataException("Razer analog response has a partial record.");
        return data;
    }
}
