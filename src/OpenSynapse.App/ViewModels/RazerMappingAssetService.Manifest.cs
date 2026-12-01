using System.Text.Json;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerMappingAssetService
{
    private sealed record AssetManifest(string? MainJs, IReadOnlyList<string> Images3x, string? Svg)
    {
        public IReadOnlyDictionary<int, string> ScriptChunks { get; init; } = new Dictionary<int, string>();

        public static AssetManifest? Parse(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
                if (!document.RootElement.TryGetProperty("files", out var files) ||
                    files.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                string? mainJs = null;
                var images = new List<string>();
                var chunks = new Dictionary<int, string>();
                string? svg = null;
                foreach (var property in files.EnumerateObject())
                {
                    if (property.NameEquals("main.js"))
                    {
                        mainJs = Value(property.Value);
                    }
                    else if (property.Name.StartsWith("static/js/", StringComparison.OrdinalIgnoreCase) &&
                        property.Name.EndsWith(".chunk.js", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(Path.GetFileName(property.Name).Split('.')[0], out var chunkId) &&
                        Value(property.Value) is { Length: > 0 } chunk)
                    {
                        chunks[chunkId] = chunk;
                    }
                    else if (IsPrd3x(property.Name) &&
                        Value(property.Value) is { Length: > 0 } image &&
                        !images.Contains(image, StringComparer.OrdinalIgnoreCase))
                    {
                        images.Add(image);
                    }
                    else if (svg is null &&
                        property.Name.Equals("static/media/prd.svg", StringComparison.OrdinalIgnoreCase))
                    {
                        svg = Value(property.Value);
                    }
                }

                return new AssetManifest(mainJs, images, svg) { ScriptChunks = chunks };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsPrd3x(string name) =>
            name.StartsWith("static/media/prd-3x", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".avif", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

        private static string? Value(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Array => element.EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            _ => null,
        };
    }
}
