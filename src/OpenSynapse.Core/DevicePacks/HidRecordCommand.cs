using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

// A get/set pair with either a scalar header or a bounded table of equal-width records.
internal sealed class HidRecordCommand
{
    private readonly HidFeatureCommand _get, _set;
    private readonly HidFeatureFrame _frame;
    private readonly bool _littleEndian;
    private readonly bool _variableLength;
    internal int[] Header { get; }
    internal int[] Row { get; }
    internal int Stride { get; }
    internal int MaxRows { get; }
    internal int Capacity => _get.Size;

    internal HidRecordCommand(HidFeatureFrame frame, PackJson spec, int headerLength, params int[] widths)
    {
        _frame = frame;
        spec.Object("get", "set", "headerOffsets", "recordOffsets", "variableLength", "wordType");
        if (widths.Any(w => w is not (1 or 2)) || widths.Contains(2) != spec.Has("wordType"))
            throw spec.Error("record-width");
        if (spec.Has("wordType")) _littleEndian = spec["wordType"].Text() switch
        {
            "u16be" => false, "u16le" => true, _ => throw spec.Error("word-type"),
        };
        _get = HidFeatureCommand.Parse(spec["get"], frame.Capacity);
        _set = HidFeatureCommand.Parse(spec["set"], frame.Capacity);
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
        if (header.Length > Header.Length) throw new ArgumentOutOfRangeException(nameof(header));
        if ((uint)count > MaxRows) throw new ArgumentOutOfRangeException(nameof(count));
        var payload = new byte[_variableLength ? Header.Length + count * Stride : Capacity];
        for (var index = 0; index < header.Length; index++) payload[Header[index]] = header[index];
        return payload;
    }

    internal ushort Word(ReadOnlySpan<byte> data) => _littleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    internal void WriteWord(Span<byte> data, ushort value)
    {
        if (_littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(data, value);
        else BinaryPrimitives.WriteUInt16BigEndian(data, value);
    }

    internal int Offset(int index) => Header.Length + index * Stride;

    internal byte[] Get(byte transaction, ReadOnlySpan<byte> header = default) => Request(transaction, false, Payload(header));
    internal byte[] Set(byte transaction, ReadOnlySpan<byte> header) => Request(transaction, true, Payload(header));

    internal byte[] Request(byte transaction, bool write, ReadOnlySpan<byte> payload)
    {
        var command = write ? _set : _get;
        if (payload.Length > command.Size) throw new ArgumentOutOfRangeException(nameof(payload));
        return _frame.Encode(transaction, command with { Size = (byte)payload.Length }, payload);
    }

    internal ReadOnlySpan<byte> Read(ReadOnlySpan<byte> response)
    {
        var data = _frame.ReadPayload(response, Header.Length, fullCapacity: false);
        if (_variableLength && (data.Length - Header.Length) % Stride != 0)
            throw new InvalidDataException("HID response has a partial record.");
        return data;
    }
}
