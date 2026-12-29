using System.Globalization;
using System.Text.Json;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class PackFormatException(string message) : Exception(message);

// Paths are assembled only from known schema keys and indices, never from untrusted text.
internal readonly record struct PackJson(JsonElement Element, string Path)
{
    public static PackJson Read(string file, ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new() { AllowDuplicateProperties = false, MaxDepth = 24 });
            return new(document.RootElement.Clone(), file);
        }
        catch (JsonException error)
        {
            throw new PackFormatException($"{file} [{error.LineNumber + 1}:{error.BytePositionInLine + 1}] invalid-json");
        }
    }

    public PackFormatException Error(string reason) => new($"{Path}: {reason}");

    public PackJson Object(params ReadOnlySpan<string> keys)
    {
        if (Element.ValueKind != JsonValueKind.Object) throw Error("object-required");
        foreach (var property in Element.EnumerateObject())
        {
            if (!keys.Contains(property.Name)) throw Error("unknown-field");
        }
        return this;
    }

    public bool Has(string key) => Element.TryGetProperty(key, out _);

    public PackJson this[string key] => Element.TryGetProperty(key, out var value)
        ? new(value, $"{Path}.{key}") : throw Error($"{key} required");

    public PackJson[] Array(int min, int max)
    {
        if (Element.ValueKind != JsonValueKind.Array || Element.GetArrayLength() < min || Element.GetArrayLength() > max)
            throw Error("array-size");
        var items = new PackJson[Element.GetArrayLength()];
        var index = 0;
        foreach (var item in Element.EnumerateArray())
        {
            items[index] = new(item, $"{Path}[{index}]");
            index++;
        }
        return items;
    }

    public string Text()
    {
        if (Element.ValueKind != JsonValueKind.String || Element.GetString() is not { Length: >= 1 and <= 96 } text ||
            text != text.Trim() || text.Any(c => c is '<' or '>' || char.GetUnicodeCategory(c) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw Error("plain-text-required");
        return text;
    }

    public string Identifier()
    {
        var text = Text();
        if (text.Length > 64 || !char.IsAsciiLetterLower(text[0]) ||
            text.Split(['.', '-']).Any(part => part.Length == 0 || part.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c))))
            throw Error("invalid-id");
        return text;
    }

    public void Require(string expected)
    {
        if (Text() != expected) throw Error("unsupported-value");
    }

    public int Integer(int min, int max)
    {
        if (Element.ValueKind != JsonValueKind.Number || !Element.TryGetInt32(out var number) || number < min || number > max)
            throw Error("integer-range");
        return number;
    }

    public byte Byte() => (byte)Integer(0, byte.MaxValue);

    public ushort HexId()
    {
        var text = Text();
        if (text.Length != 4 || !ushort.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) || id == 0)
            throw Error("four-hex-digits-required");
        return id;
    }

    public bool Boolean() => Element.ValueKind is JsonValueKind.True or JsonValueKind.False
        ? Element.GetBoolean() : throw Error("boolean-required");
}
