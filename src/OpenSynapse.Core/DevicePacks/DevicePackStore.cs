using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.DevicePacks;

public sealed class DevicePackStore
{
    // A single rename publishes the new bytes, rollback version and permission together.
    private sealed record Slot(byte[] Current, byte[]? Previous, bool Enabled)
    {
        public bool FromCatalog { get; init; }
        public bool PreviousFromCatalog { get; init; }
    }

    private static readonly Lock FileGate = new();
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private readonly string _directory = AppDataPaths.Combine("device-packs");

    public int LastLoadFailures { get; private set; }

    public IReadOnlyList<InstalledDevicePack> Load()
    {
        lock (FileGate)
        {
            LastLoadFailures = 0;
            if (!Directory.Exists(_directory)) return [];
            var installed = new List<InstalledDevicePack>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(_directory, "*.pack"))
                {
                    try { installed.Add(Read(file).Installed); }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
                    {
                        LastLoadFailures++;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LastLoadFailures++; }
            return installed;
        }
    }

    // A connected row only retains the parsed definition. Reopen its exact installed version
    // on demand rather than keeping a second, compressed copy of every installed package.
    public PackAuthorDraft OpenDraft(DevicePack source)
    {
        if (source.Archive is { } preview) return new(preview);
        byte[] bytes;
        lock (FileGate)
        {
            var (slot, installed) = Read(FileFor(source.Id));
            if (installed.Pack.Version != source.Version) throw new InvalidDataException("manifest.json.version: source-changed");
            bytes = slot.Current;
        }
        return new(bytes);
    }

    public InstalledDevicePack Install(DevicePack pack)
    {
        // Install the exact preview bytes even if the original download changed or disappeared.
        var bytes = pack.Archive ?? throw new InvalidDataException("archive: preview-required");
        lock (FileGate)
        {
            var file = FileFor(pack.Id);
            byte[]? previous = null;
            var previousFromCatalog = false;
            if (File.Exists(file))
            {
                var current = Read(file);
                if (current.Installed.Pack.Version >= pack.Version)
                    throw new InvalidDataException("manifest.json.version: newer-version-required");
                previous = current.Installed.Revoked ? current.Slot.Previous : current.Slot.Current;
                previousFromCatalog = current.Installed.Revoked ? current.Slot.PreviousFromCatalog : current.Slot.FromCatalog;
            }
            return Save(pack.Id, pack.Version, new(bytes, previous, false)
                { FromCatalog = pack.FromCatalog, PreviousFromCatalog = previousFromCatalog });
        }
    }

    // This local denial survives uninstall and applies to every copy of the same ID/version.
    private string DenialFor(DevicePack pack) => $"{FileFor(pack.Id)}.{pack.Version}.revoked";

    public bool IsRevoked(DevicePack pack)
    {
        try { _ = File.GetAttributes(DenialFor(pack)); return true; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    public void Revoke(DevicePack selected)
    {
        lock (FileGate)
        {
            var (_, installed) = Read(FileFor(selected.Id));
            if (installed.Pack.Version != selected.Version) throw new InvalidDataException("manifest.json.version: source-changed");
            using var denial = File.Open(DenialFor(selected), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
    }

    public InstalledDevicePack SetEnabled(string id, bool enabled)
    {
        lock (FileGate)
        {
            var (slot, installed) = Read(FileFor(id));
            if (enabled && installed.Pack.IsOfflineProtocol) throw new InvalidDataException("protocol.json: offline-only");
            if (enabled == installed.Enabled) return installed;
            return Save(id, installed.Pack.Version, slot with { Enabled = enabled });
        }
    }

    public InstalledDevicePack Rollback(string id)
    {
        lock (FileGate)
        {
            var (slot, installed) = Read(FileFor(id));
            if (slot.Previous is null || installed.PreviousVersion is null) throw new InvalidDataException("archive: no-rollback");
            return Save(id, installed.PreviousVersion, new(slot.Previous, null, false) { FromCatalog = slot.PreviousFromCatalog });
        }
    }

    public void Uninstall(string id)
    {
        lock (FileGate) File.Delete(FileFor(id));
    }

    private string FileFor(string id)
    {
        if (id.Length is < 1 or > 64 || id.Any(c => !char.IsAscii(c))) throw new InvalidDataException("manifest.json.id: invalid-id");
        return Path.Combine(_directory, Convert.ToHexString(Encoding.ASCII.GetBytes(id)) + ".pack");
    }

    private (Slot Slot, InstalledDevicePack Installed) Read(string file, string? target = null)
    {
        using var stream = File.OpenRead(file);
        // Two base64 archives plus the JSON envelope.
        if (stream.Length > DevicePackArchive.MaxArchiveBytes * 3) throw new InvalidDataException("archive: slot-size");
        var slot = JsonSerializer.Deserialize<Slot>(stream, Options) ?? throw new InvalidDataException("archive: empty-slot");
        var pack = DevicePackArchive.Parse(slot.Current) with { FromCatalog = slot.FromCatalog };
        var previous = slot.Previous is null ? null : DevicePackArchive.Parse(slot.Previous);
        if (FileFor(pack.Id) != (target ?? file) || previous is not null && (previous.Id != pack.Id || previous.Version >= pack.Version) ||
            slot.Enabled && pack.IsOfflineProtocol)
            throw new InvalidDataException("archive: inconsistent-slot");
        var revoked = IsRevoked(pack);
        var rollback = previous is not null && !IsRevoked(previous) ? previous.Version : null;
        return (slot, new(pack, slot.Enabled && !revoked, rollback) { Revoked = revoked });
    }

    private InstalledDevicePack Save(string id, Version expected, Slot slot)
    {
        Directory.CreateDirectory(_directory);
        var file = FileFor(id);
        var temporary = $"{file}.tmp-{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, slot, Options);
                stream.Flush(flushToDisk: true);
            }
            var verified = Read(temporary, file).Installed;
            if (verified.Pack.Version != expected) throw new InvalidDataException("manifest.json.version: preview-mismatch");
            if (verified.Revoked) throw new InvalidDataException("manifest.json.version: revoked");
            File.Move(temporary, file, overwrite: true);
            return verified;
        }
        finally { File.Delete(temporary); }
    }
}
