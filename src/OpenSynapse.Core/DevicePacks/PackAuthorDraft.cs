using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>Edits a validated archive in memory. Nothing is extracted or sent to a device.</summary>
public sealed class PackAuthorDraft
{
    private readonly byte[] _source;
    private readonly Dictionary<string, JsonObject> _documents = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, JsonObject> Documents => _documents;

    // The store supplies only the bytes already checked by DevicePackArchive.
    internal PackAuthorDraft(byte[] source)
    {
        _source = source;
        using var archive = new ZipArchive(new MemoryStream(source, writable: false), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries.Where(e => !PackPresentation.IsPngPath(e.FullName)))
        {
            using var stream = entry.Open();
            _documents.Add(entry.FullName, JsonNode.Parse(stream)!.AsObject());
        }
    }

    public JsonObject GetOrAddLayout() => GetOrAdd("layout.json", () => new() { ["views"] = new JsonArray() });
    public JsonObject GetOrAddLighting() => GetOrAdd("lighting.json", () => new()
    {
        ["rows"] = 8, ["columns"] = 8, ["static"] = false, ["order"] = "RGB", ["maxFps"] = 0, ["leds"] = new JsonArray(),
    });

    private JsonObject GetOrAdd(string path, Func<JsonObject> create) =>
        _documents.TryGetValue(path, out var doc) ? doc : _documents[path] = create();

    public void Remove(string path)
    {
        if (path is "layout.json" or "lighting.json" || PackFixture.IsPath(path)) _documents.Remove(path);
    }

    public string AddFixture(string json)
    {
        if (!_documents.ContainsKey("protocol.json")) throw new InvalidDataException("fixtures: offline-protocol-required");
        if (_documents.Keys.Count(PackFixture.IsPath) >= 32) throw new InvalidDataException("fixtures: count");
        int index = 1;
        while (_documents.ContainsKey($"fixtures/sample-{index}.json")) index++;
        var path = $"fixtures/sample-{index}.json";
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException($"{path}: size");
        try
        {
            var fixture = PackJson.Read(path, bytes);
            if (fixture.Element.ValueKind != JsonValueKind.Object) throw fixture.Error("object-required");
            _documents.Add(path, JsonNode.Parse(bytes)!.AsObject());
            // Only expose verified schema shapes to the form editor, including newly pasted vectors.
            Verify();
            return path;
        }
        catch (PackFormatException e) { throw new InvalidDataException(e.Message); }
        catch { _documents.Remove(path); throw; }
    }

    // Freeze the entire edited archive. The preview and export always use this same snapshot.
    public DevicePack Verify()
    {
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var original = new ZipArchive(new MemoryStream(_source, writable: false), ZipArchiveMode.Read);
            foreach (var entry in original.Entries.Where(e => PackPresentation.IsPngPath(e.FullName)))
            {
                using var source = entry.Open();
                using var image = output.CreateEntry(entry.FullName).Open();
                source.CopyTo(image);
            }
            foreach (var (path, document) in _documents)
            {
                using var destination = output.CreateEntry(path).Open();
                using var writer = new Utf8JsonWriter(destination);
                document.WriteTo(writer);
            }
        }
        var bytes = buffer.ToArray();
        return DevicePackArchive.Parse(bytes) with { Archive = bytes };
    }

    public static void Export(DevicePack verified, string path)
    {
        var bytes = verified.Archive ?? throw new InvalidDataException("archive: preview-required");
        var target = DevicePackArchive.LocalPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $"{Guid.NewGuid():N}.osdevice");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            var reloaded = DevicePackArchive.Read(temporary);
            if (!bytes.AsSpan().SequenceEqual(reloaded.Archive)) throw new InvalidDataException("archive: preview-mismatch");
            File.Move(temporary, target, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
