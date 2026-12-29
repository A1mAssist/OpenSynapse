namespace OpenSynapse.Core.DevicePacks;

/// <summary>A user-selected, unverified snapshot. Scanning has no installation or device side effects.</summary>
public sealed record LocalPackCatalog(IReadOnlyList<LocalPackCatalog.Entry> Items, int Skipped)
{
    public sealed class Entry
    {
        private readonly byte[] _bytes;
        public string FileName { get; }
        public string Id { get; }
        public Version Version { get; }
        public string Name { get; }

        internal Entry(DevicePack pack, string fileName, string language)
        {
            FileName = fileName;
            Id = pack.Id;
            Version = pack.Version;
            Name = pack.DisplayName(language);
            _bytes = pack.Archive!;
        }

        // Keep only bounded compressed bytes, never a path that can point elsewhere after selection.
        public DevicePack Preview() => DevicePackArchive.Parse(_bytes) with { Archive = _bytes, FromCatalog = true };
    }

    public static LocalPackCatalog Read(string directory, string language)
    {
        var root = new DirectoryInfo(directory);
        const FileAttributes excluded = FileAttributes.ReparsePoint | FileAttributes.Offline;
        if (root.FullName.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(root.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("catalog: local-folder-required");
        for (var current = root; current is not null; current = current.Parent)
            if ((current.Attributes & excluded) != 0) throw new InvalidDataException("catalog: local-folder-required");

        const int limit = 32;
        var files = root.EnumerateFiles("*.osdevice", SearchOption.TopDirectoryOnly).Take(limit + 1).ToArray();
        if (files.Length > limit) throw new InvalidDataException("catalog: too-many-files");
        var entries = new List<Entry>();
        var remaining = 32 * 1024 * 1024;
        foreach (var file in files)
        {
            DevicePack pack;
            try
            {
                if ((file.Attributes & excluded) != 0) continue;
                pack = DevicePackArchive.Read(file.FullName);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { continue; }
            remaining -= pack.Archive!.Length;
            if (remaining < 0) throw new InvalidDataException("catalog: too-large");
            entries.Add(new(pack, file.Name, language));
        }
        var unique = entries.GroupBy(entry => (entry.Id, entry.Version)).Where(group => group.Count() == 1)
            .Select(group => group.Single()).OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ThenByDescending(entry => entry.Version).ToArray();
        return new(unique, files.Length - unique.Length);
    }
}
