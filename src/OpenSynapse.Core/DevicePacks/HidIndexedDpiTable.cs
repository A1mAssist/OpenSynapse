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

    internal (byte Storage, byte Active, PackDpiStage[] Stages) Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < _header || data[_count] < 1 || data[_count] > MaxCount ||
            data[_active] < 1 || data[_active] > data[_count] || data.Length < Size(data[_count]))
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
