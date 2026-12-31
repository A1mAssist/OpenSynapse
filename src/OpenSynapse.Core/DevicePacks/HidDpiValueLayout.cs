namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidDpiValueLayout
{
    private readonly int _scale, _byteMaximum, _p1Base, _p1Step, _x, _y, _readLength, _writeLength;

    internal int ReadLength => _readLength;
    internal int WriteLength => _writeLength;
    internal int ByteScale => _scale;

    internal HidDpiValueLayout(PackJson data)
    {
        data.Object("byteScale", "byteMaximum", "p1Base", "p1Step", "u16");
        _scale = data["byteScale"].Integer(1, ushort.MaxValue);
        _byteMaximum = data["byteMaximum"].Integer(1, byte.MaxValue);
        _p1Base = data["p1Base"].Integer(0, 255);
        _p1Step = data["p1Step"].Integer(1, 255);
        var word = data["u16"].Object("xOffset", "yOffset", "readLength", "writeLength");
        _readLength = word["readLength"].Integer(5, 80);
        _writeLength = word["writeLength"].Integer(7, 80);
        _x = word["xOffset"].Integer(1, Math.Min(_readLength, _writeLength) - 2);
        _y = word["yOffset"].Integer(1, Math.Min(_readLength, _writeLength) - 2);
        if (Enumerable.Range(_x, 2).Intersect(Enumerable.Range(_y, 2)).Any()) throw word["yOffset"].Error("overlap");
    }

    internal int ReadByte(byte value) => (int)Math.Round(value / (double)_byteMaximum * _scale, 2);
    internal byte WriteByte(int value) => checked((byte)(int)Math.Round(value / (double)_scale * _byteMaximum, 2));
    internal int ReadP1(byte value) => value * _p1Step + _p1Base;
    internal (int X, int Y) ReadWords(ReadOnlySpan<byte> data, bool byteEncoding)
    {
        if (data.Length < (byteEncoding ? 2 : _readLength))
            throw new InvalidDataException("DPI response is too short.");
        if (byteEncoding)
            return (ReadByte(data[0]), ReadByte(data[1]));
        return (ReadU16X(data), (data[_y] << 8) | data[_y + 1]);
    }

    internal byte[] WriteWords(byte storage, int x, int y, bool byteEncoding)
    {
        if (byteEncoding) return [WriteByte(x), WriteByte(y), 0];
        var data = new byte[_writeLength];
        data[0] = storage;
        data[_x] = checked((byte)(x >> 8));
        data[_x + 1] = (byte)x;
        data[_y] = checked((byte)(y >> 8));
        data[_y + 1] = (byte)y;
        return data;
    }

    internal (int X, int Y) ReadP1Pair(ReadOnlySpan<byte> response)
    {
        if (response.Length < 2) throw new InvalidDataException("DPI response is too short.");
        return (ReadP1(response[0]), ReadP1(response[1]));
    }

    internal int ReadU16X(ReadOnlySpan<byte> args) => (args[_x] << 8) | args[_x + 1];
}
