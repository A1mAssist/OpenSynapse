namespace OpenSynapse.Core.DevicePacks;

// Fixed RGB row reports with one literal header per output and an inclusive last-pixel index.
internal sealed class HidRgbRowFrame
{
    private readonly byte[][] _headers;
    private readonly int _lastPixelOffset;
    private readonly int _maxPixels;

    internal int Length { get; }
    internal int PortCount => _headers.Length;

    internal HidRgbRowFrame(PackJson json, int maxPixels)
    {
        json.Object("length", "headers", "lastPixelOffset");
        Length = json["length"].Integer(4, 1024);
        _headers = json["headers"].Array(1, 256)
            .Select(header => header.Array(1, Length - 3).Select(value => value.Byte()).ToArray()).ToArray();
        var headerLength = _headers[0].Length;
        if (_headers.Any(header => header.Length != headerLength))
            throw json["headers"].Error("header-length-mismatch");
        _lastPixelOffset = json["lastPixelOffset"].Integer(0, headerLength - 1);
        if (_headers.Any(header => header[_lastPixelOffset] != 0))
            throw json["lastPixelOffset"].Error("last-pixel-slot-must-be-zero");
        if (maxPixels < 1 || maxPixels > Math.Min(256, (Length - headerLength) / 3))
            throw json.Error("invalid-pixel-capacity");
        _maxPixels = maxPixels;
    }

    internal byte ReportId(int port) => _headers[port][0];

    internal byte[] Encode<T>(int port, IReadOnlyList<T> colors, Func<T, (byte R, byte G, byte B)> rgb)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if ((uint)port >= PortCount) throw new ArgumentOutOfRangeException(nameof(port));
        if (colors.Count < 1 || colors.Count > _maxPixels) throw new ArgumentOutOfRangeException(nameof(colors));

        var frame = new byte[Length];
        var header = _headers[port];
        header.CopyTo(frame, 0);
        frame[_lastPixelOffset] = (byte)(colors.Count - 1);
        for (int i = 0, offset = header.Length; i < colors.Count; i++, offset += 3)
        {
            var (r, g, b) = rgb(colors[i]);
            frame[offset] = r;
            frame[offset + 1] = g;
            frame[offset + 2] = b;
        }

        return frame;
    }
}
