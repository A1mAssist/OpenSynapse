using System.Globalization;

namespace OpenSynapse.Core.Diagnostics;

public static class DiagnosticFileRetention
{
    public static void PruneCrashReports(string directory) =>
        Prune(directory, "crash-", ".txt", 10, 10 * 1024 * 1024, TimeSpan.FromDays(30));

    public static void PruneLogBundles(string directory) =>
        Prune(directory, "OpenSynapse-logs-", ".zip", 5, 100 * 1024 * 1024, TimeSpan.FromDays(14));

    public static bool IsGeneratedFileName(string name, string prefix, string extension)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
            !name.EndsWith(extension, StringComparison.Ordinal)) return false;
        var stamp = name[prefix.Length..^extension.Length];
        if (stamp.Length == 52 && stamp[19] == '-' &&
            Guid.TryParseExact(stamp[20..], "N", out _)) stamp = stamp[..19];
        return DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _);
    }

    public static bool IsSafeDirectory(string directory)
    {
        try
        {
            for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
            {
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static void Prune(string directory, string prefix, string extension,
        int maxCount, long maxBytes, TimeSpan maxAge)
    {
        if (!IsSafeDirectory(directory)) return;
        try
        {
            if (!Directory.Exists(directory)) return;
            var now = DateTime.UtcNow;
            var retained = new List<FileInfo>(maxCount + 1);
            foreach (var path in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                try
                {
                    var file = new FileInfo(path);
                    if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) continue;
                    // Only our GUID-named abandoned staging files are eligible; an active export is left alone.
                    if (file.Name.EndsWith(extension + ".partial", StringComparison.Ordinal) &&
                        file.Name.Length == prefix.Length + 52 + extension.Length + 8 &&
                        IsGeneratedFileName(file.Name[..^8], prefix, extension))
                    {
                        if (now - file.LastWriteTimeUtc > TimeSpan.FromDays(1)) file.Delete();
                        continue;
                    }
                    if (!IsGeneratedFileName(file.Name, prefix, extension)) continue;
                    if (now - file.LastWriteTimeUtc > maxAge || file.Length > maxBytes)
                    {
                        file.Delete();
                        continue;
                    }
                    retained.Add(file);
                    retained.Sort((left, right) =>
                    {
                        var order = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
                        return order != 0 ? order : StringComparer.Ordinal.Compare(right.Name, left.Name);
                    });
                    while (retained.Count > maxCount || retained.Sum(item => item.Length) > maxBytes)
                    {
                        var oldest = retained[^1];
                        retained.RemoveAt(retained.Count - 1);
                        oldest.Delete();
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A concurrently read, removed or locked file must not fail report creation.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Retention is best effort; never recursively delete or follow directory links.
        }
    }
}
