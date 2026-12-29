using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSynapse.Core.DevicePacks;

public sealed class PackPresentation
{
    private readonly Dictionary<(int Match, string Role), byte[]> _images = [];
    private readonly Dictionary<(string Language, string Key), string> _labels = [];
    internal PackPresentation() { }

    public string Translate(string language, string key, string fallback) => _labels.GetValueOrDefault((language, key), fallback);
    public Stream? OpenImage(string role, int match = 0) =>
        (_images.GetValueOrDefault((match, role)) ?? _images.GetValueOrDefault((-1, role))) is { } bytes
            ? new MemoryStream(bytes, writable: false) : null;

    internal static bool IsPngPath(string path) => path.Length is > 11 and <= 80 && path.StartsWith("assets/", StringComparison.Ordinal) &&
        path.EndsWith(".png", StringComparison.Ordinal) && path[7..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    internal static bool IsLocalePath(string path) => path is "locales/zh-CN.json" or "locales/zh-TW.json" or "locales/en-US.json"
        or "locales/de-DE.json" or "locales/fr-FR.json" or "locales/ja-JP.json" or "locales/ko-KR.json" or "locales/ru-RU.json";

    internal static PackPresentation Read(Dictionary<string, PackJson> files, Dictionary<string, byte[]> images, int matches)
    {
        var result = new PackPresentation();
        foreach (var (path, locale) in files.Where(f => IsLocalePath(f.Key)))
        {
            var language = path[8..^5];
            locale.Object("name", "labels");
            string Plain(PackJson value)
            {
                var text = value.Text();
                if (text.Contains("://") || text.Contains('\\')) throw value.Error("plain-text-required");
                return text;
            }
            if (locale.Has("name")) result._labels.Add((language, "name"), Plain(locale["name"]));
            if (!locale.Has("labels")) continue;
            foreach (var item in locale["labels"].Array(1, 128))
            {
                item.Object("id", "text");
                if (!result._labels.TryAdd((language, "label." + item["id"].Identifier()), Plain(item["text"])))
                    throw item.Error("duplicate");
            }
        }
        var used = new HashSet<string>();
        var pixels = 4 * 1024 * 1024;
        void Map(PackJson row, int match)
        {
            void Add(PackJson source, string key)
            {
                if (!source.Has(key)) return;
                var path = source[key].Text();
                if (!images.TryGetValue(path, out var bytes)) throw source[key].Error("missing-image");
                if (used.Add(path)) pixels -= ValidatePng(bytes, pixels);
                result._images.Add((match, key), bytes);
            }
            Add(row, "icon");
            Add(row, "deviceImage");
            if (row.Has("views"))
            {
                var views = row["views"].Object("top", "left", "right");
                foreach (var view in new[] { "top", "left", "right" }) Add(views, view);
            }
        }
        if (files.TryGetValue("assets.json", out var assets))
        {
            Map(assets.Object("icon", "deviceImage", "views", "models"), -1);
            var seen = new HashSet<int>();
            if (assets.Has("models")) foreach (var model in assets["models"].Array(1, matches))
            {
                model.Object("match", "icon", "deviceImage", "views");
                var index = model["match"].Integer(0, matches - 1);
                if (!seen.Add(index)) throw model.Error("duplicate");
                Map(model, index);
            }
        }
        if (images.Count != used.Count) throw new PackFormatException("assets.json: unused-image");
        return result;
    }

    // Restrict the platform decoder to one bounded RGB/RGBA surface without embedded profiles.
    private static int ValidatePng(ReadOnlySpan<byte> png, int remaining)
    {
        static int Int(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data);
        static PackFormatException Bad() => new("assets.json: invalid-png");
        if (png.Length < 45 || !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw Bad();
        var width = Int(png[16..]);
        var height = Int(png[20..]);
        if (width is < 1 or > 2048 || height is < 1 or > 2048 || width * height > remaining ||
            png[24] != 8 || png[25] is not (2 or 6) || (png[26] | png[27] | png[28]) != 0) throw Bad();
        var row = new byte[1 + width * (png[25] == 2 ? 3 : 4)];
        using var data = new MemoryStream();
        var header = true;
        for (png = png[8..]; png.Length >= 12;)
        {
            var size = Int(png);
            if (size < 0 || size > png.Length - 12) throw Bad();
            var type = png[4..8];
            var payload = png.Slice(8, size);
            uint crc = uint.MaxValue;
            foreach (var b in png.Slice(4, 4 + size))
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
            }
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(png[(8 + size)..])) throw Bad();
            png = png[(12 + size)..];
            if (header)
            {
                if (!type.SequenceEqual("IHDR"u8) || size != 13) throw Bad();
                header = false;
            }
            else if (type.SequenceEqual("IDAT"u8)) data.Write(payload);
            else if (type.SequenceEqual("IEND"u8) && size == 0 && png.IsEmpty)
            {
                data.Position = 0;
                using var decoded = new ZLibStream(data, CompressionMode.Decompress);
                try
                {
                    for (var y = 0; y < height; y++)
                        if (decoded.ReadAtLeast(row, row.Length, false) != row.Length || row[0] > 4) throw Bad();
                    if (decoded.ReadByte() != -1) throw Bad();
                }
                catch (InvalidDataException) { throw Bad(); }
                return width * height;
            }
            else if (!(type.SequenceEqual("sRGB"u8) && size == 1 || type.SequenceEqual("pHYs"u8) && size == 9 ||
                       type.SequenceEqual("gAMA"u8) && size == 4 || type.SequenceEqual("cHRM"u8) && size == 32)) throw Bad();
        }
        throw Bad();
    }
}
