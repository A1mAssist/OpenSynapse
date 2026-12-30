using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidIndexedDpiTable
{
    private readonly int _header, _storage, _active, _count, _stride, _number, _x, _y, _z, _writeBase;
    private readonly bool _littleEndian;
    private readonly byte[] _readBases;
    private readonly ushort[] _clearMetadata;
    internal int MaxCount { get; }
    internal int Size(int count) => _header + _stride * count;

    internal HidIndexedDpiTable(PackJson data, int capacity)
    {
        data.Object("header", "row", "maxCount", "readBases", "writeBase", "clearMetadata");
        var header = data["header"].Object("length", "storage", "active", "count");
        var row = data["row"].Object("length", "number", "x", "y", "z", "type");
        _header = header["length"].Integer(3, capacity);
        _stride = row["length"].Integer(7, capacity - _header);
        MaxCount = data["maxCount"].Integer(1, (capacity - _header) / _stride);
        var used = new HashSet<int>();
        _storage = Field(header["storage"], _header);
        _active = Field(header["active"], _header);
        _count = Field(header["count"], _header);
        used.Clear();
        _number = Field(row["number"], _stride);
        _x = Field(row["x"], _stride, 2);
        _y = Field(row["y"], _stride, 2);
        _z = Field(row["z"], _stride, 2);
        _littleEndian = row["type"].Text() switch
        {
            "u16be" => false, "u16le" => true, _ => throw row["type"].Error("unsupported-value"),
        };
        _readBases = data["readBases"].Array(1, 2).Select(item => (byte)item.Integer(0, 1)).ToArray();
        _writeBase = data["writeBase"].Integer(0, 1);
        _clearMetadata = data["clearMetadata"].Array(0, 256).Select(item => item.HexId()).ToArray();

        int Field(PackJson field, int length, int width = 1)
        {
            int offset = field.Integer(0, length - width);
            for (int i = 0; i < width; i++)
                if (!used.Add(offset + i)) throw field.Error("overlap");
            return offset;
        }
    }

    // A key press changes only the active id. Keep opaque metadata and nonconsecutive ids intact.
    internal int ActiveOffset => _active;

    private bool HasRows(ReadOnlySpan<byte> table) => table.Length >= _header && table[_count] >= 1 &&
        table[_count] <= MaxCount && table.Length >= Size(table[_count]);

    internal byte? Step(ReadOnlySpan<byte> table, int step, bool wrap)
    {
        if (!HasRows(table)) return null;
        int count = table[_count];
        for (var i = 0; i < count; i++)
        {
            if (table[Size(i) + _number] != table[_active]) continue;
            var next = wrap ? ((i + step) % count + count) % count : Math.Clamp(i + step, 0, count - 1);
            return table[Size(next) + _number];
        }
        return null;
    }

    internal sealed class Selection
    {
        private readonly HidIndexedDpiTable _rows;
        private readonly HidFeatureFrame _frame;
        private readonly int _skip, _numberDelta;
        private readonly bool _fullPayload;
        internal HidFeatureCommand Get { get; }
        internal HidFeatureCommand Set { get; }
        internal byte Storage { get; }

        internal Selection(HidFeatureOperations feature, PackJson data)
        {
            data.Object("read", "write", "omitStorage", "numberDelta", "fullPayload");
            _rows = feature.Stages ?? throw data.Error("missing-stage-layout");
            _frame = feature.Frame;
            Get = feature.Commands[data.Has("read") ? data["read"].Text() : feature.GetStages.Key];
            Set = feature.Commands[data.Has("write") ? data["write"].Text() : feature.SetStages.Key];
            Storage = feature.Storage;
            _skip = data.Has("omitStorage") && data["omitStorage"].Boolean() ? 1 : 0;
            _numberDelta = data.Has("numberDelta") ? data["numberDelta"].Integer(-1, 1) : 0;
            _fullPayload = data.Has("fullPayload") && data["fullPayload"].Boolean();
            if ((_skip != 0 && _rows._storage != 0) || _rows.Size(_rows.MaxCount) - _skip > Math.Min(Get.Size, Set.Size))
                throw data.Error("invalid-stage-selection-layout");
        }

        // The transport already checked the reply. Some devices fill the receive window past the declared size.
        internal byte[]? Capture(ReadOnlySpan<byte> reply)
        {
            if (reply.Length < _frame.PayloadOffset + _rows._header - _skip) return null;
            var data = reply[_frame.PayloadOffset..];
            var count = data[_rows._count - _skip];
            if (count < 1 || count > _rows.MaxCount) return null;
            int used = _rows.Size(count) - _skip;
            if (data.Length < used || (!_fullPayload && reply[_frame.SizeOffset] < used)) return null;
            var table = new byte[used + _skip];
            if (_skip != 0) table[0] = Storage;
            data[..used].CopyTo(table.AsSpan(_skip));
            return table;
        }

        internal byte[]? Payload(ReadOnlySpan<byte> table)
        {
            if (!_rows.HasRows(table)) return null;
            var count = table[_rows._count];
            var data = table[_skip.._rows.Size(count)].ToArray();
            for (var i = 0; i < count && _numberDelta != 0; i++)
            {
                var offset = _rows.Size(i) + _rows._number - _skip;
                var number = data[offset] + _numberDelta;
                if (number is < 0 or > byte.MaxValue) return null;
                data[offset] = (byte)number;
            }
            return data;
        }
    }

    internal (byte Storage, byte Active, PackDpiStage[] Stages) Read(ReadOnlySpan<byte> data)
    {
        if (!HasRows(data) || data[_active] < 1 || data[_active] > data[_count])
            throw new InvalidDataException("Device returned an invalid DPI stage header.");
        var first = data[_header + _number];
        if (!_readBases.Contains(first)) throw new InvalidDataException("Device returned an unknown DPI stage number base.");
        var stages = new PackDpiStage[data[_count]];
        for (var i = 0; i < stages.Length; i++)
        {
            var row = data.Slice(Size(i), _stride);
            if (row[_number] != first + i) throw new InvalidDataException("DPI stage numbers are not contiguous.");
            stages[i] = new((byte)(i + 1), ReadWord(row[_x..]), ReadWord(row[_y..]), ReadWord(row[_z..]));
        }
        return (data[_storage], data[_active], stages);
    }

    internal byte[] Encode(ushort product, byte storage, byte active, ReadOnlySpan<PackDpiStage> stages)
    {
        if (stages.Length < 1 || stages.Length > MaxCount || active < 1 || active > stages.Length)
            throw new ArgumentOutOfRangeException(nameof(stages));
        var data = new byte[Size(stages.Length)];
        data[_storage] = storage;
        data[_active] = active;
        data[_count] = (byte)stages.Length;
        var clear = _clearMetadata.Contains(product);
        for (int i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            if (stage.Number != i + 1 || (uint)stage.Z > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(stages));
            var row = data.AsSpan(Size(i), _stride);
            row[_number] = (byte)(i + _writeBase);
            WriteWord(row[_x..], checked((ushort)stage.X));
            WriteWord(row[_y..], checked((ushort)stage.Y));
            if (!clear) WriteWord(row[_z..], (ushort)stage.Z);
        }
        return data;
    }

    private ushort ReadWord(ReadOnlySpan<byte> word) => _littleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(word) : BinaryPrimitives.ReadUInt16BigEndian(word);

    private void WriteWord(Span<byte> word, ushort value)
    {
        if (_littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(word, value);
        else BinaryPrimitives.WriteUInt16BigEndian(word, value);
    }
}
