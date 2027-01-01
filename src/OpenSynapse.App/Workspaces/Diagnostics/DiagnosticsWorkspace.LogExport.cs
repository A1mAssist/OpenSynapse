using System.IO.Compression;
using System.Text;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DiagnosticsWorkspace
{
    public Task<string> ExportLogBundleAsync(CancellationToken cancellationToken = default)
    {
        // CreateReport touches bound rows and localized UI state; snapshot before leaving the dispatcher.
        var report = CreateReport();
        var logDirectory = AppDataPaths.Combine("logs");
        var serviceDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "OpenSynapse");
        var thxLogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Razer",
            "RazerAppEngine",
            "User Data",
            "Logs");
        return Task.Run(() => WriteLogBundle(report, logDirectory, serviceDirectory, thxLogDirectory,
            cancellationToken), cancellationToken);
    }

    internal static string WriteLogBundle(string report, string logDirectory, string serviceDirectory,
        string thxLogDirectory, CancellationToken cancellationToken)
    {
        const int maxFileBytes = 2 * 1024 * 1024;
        const int maxTotalBytes = 16 * 1024 * 1024;
        const int maxFiles = 64;
        const int maxScannedEntries = 256;
        var issues = new List<string>();
        var issueCount = 0;
        var scanned = 0;
        var directories = 0;
        var files = new List<(string Path, string Name, long Length, DateTime Written, int Priority)>();
        void Warn(string message)
        {
            issueCount++;
            if (issues.Count < 64) issues.Add(message.Length > 512 ? message[..512] : message);
        }
        void AddFile(string sourcePath, string entryName, int priority)
        {
            try
            {
                var attributes = File.GetAttributes(sourcePath);
                var file = new FileInfo(sourcePath);
                if (!DiagnosticFileRetention.IsSafeDirectory(file.DirectoryName!) ||
                    (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                {
                    Warn($"Skipped link: {entryName}");
                    return;
                }
                files.Add((sourcePath, entryName.Replace('\\', '/'), file.Length, file.LastWriteTimeUtc, priority));
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                // These optional logs may not have been created yet.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Warn($"Skipped {entryName}: {exception.Message}");
            }
        }
        void Collect(string root, string entryPrefix, Func<string, bool> accept, bool recursive, int priority)
        {
            var pending = new Queue<(string Path, int Depth)>();
            pending.Enqueue((root, 0));
            while (pending.TryDequeue(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (directories >= 32 || scanned >= maxScannedEntries)
                {
                    Warn("Collection stopped at 32 directories / 256 entries.");
                    return;
                }
                directories++;
                if (!DiagnosticFileRetention.IsSafeDirectory(directory.Path))
                {
                    Warn($"Skipped linked directory: {entryPrefix}");
                    continue;
                }
                try
                {
                    foreach (var entry in new DirectoryInfo(directory.Path).EnumerateFileSystemInfos())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (scanned++ >= maxScannedEntries)
                        {
                            Warn("Collection stopped at 256 entries.");
                            return;
                        }
                        try
                        {
                            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                Warn($"Skipped link: {entry.Name}");
                                continue;
                            }
                            if ((entry.Attributes & FileAttributes.Directory) != 0)
                            {
                                if (recursive)
                                {
                                    if (directory.Depth < 3) pending.Enqueue((entry.FullName, directory.Depth + 1));
                                    else Warn($"Skipped directory beyond depth 3: {entry.Name}");
                                }
                            }
                            else if (accept(entry.Name))
                            {
                                AddFile(entry.FullName, Path.Combine(entryPrefix, Path.GetRelativePath(root, entry.FullName)), priority);
                            }
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            Warn($"Skipped {entry.Name}: {exception.Message}");
                        }
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    // THX and crash directories are optional.
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Warn($"Cannot enumerate {entryPrefix}: {exception.Message}");
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!LocalDiagnosticLog.FlushAll()) Warn("Some queued application logs could not be flushed.");
        AddFile(Path.Combine(logDirectory, "opensynapse.log"), "opensynapse.log", 0);
        AddFile(Path.Combine(logDirectory, "opensynapse.log.previous"), "opensynapse.log.previous", 0);
        AddFile(Path.Combine(serviceDirectory, "logs", "service-install.log"), "service-install.log", 0);
        AddFile(Path.Combine(serviceDirectory, "logs", "service-install.log.previous"), "service-install.log.previous", 0);
        AddFile(Path.Combine(serviceDirectory, "ChromaBroker.log"), "ChromaBroker.log", 0);
        Collect(logDirectory, "", name => DiagnosticFileRetention.IsGeneratedFileName(name, "crash-", ".txt"), false, 1);
        Collect(thxLogDirectory, "thx", name => name.StartsWith("Thx", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".log", StringComparison.OrdinalIgnoreCase), false, 2);
        Collect(Path.Combine(thxLogDirectory, "ThxV3Native"), "thx/ThxV3Native", _ => true, true, 2);

        if (report.Length > 256 * 1024)
        {
            report = report[..(256 * 1024)] + "\n[report truncated]";
            Warn("diagnostics.txt truncated at 256 Ki characters.");
        }
        var remaining = maxTotalBytes - Encoding.UTF8.GetByteCount(report) - 256 * 1024;
        var exportDirectory = Path.Combine(logDirectory, "exports");
        if (!DiagnosticFileRetention.IsSafeDirectory(exportDirectory))
            throw new IOException("The diagnostics export directory is a link.");
        Directory.CreateDirectory(exportDirectory);
        var path = Path.Combine(exportDirectory, $"OpenSynapse-logs-{DateTimeOffset.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.zip");
        var partialPath = path + ".partial";
        var partialCreated = false;
        var included = 0;
        try
        {
            using (var stream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                partialCreated = true;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var file in files.OrderBy(file => file.Priority).ThenByDescending(file => file.Written))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (included >= maxFiles || file.Length > maxFileBytes || file.Length > remaining)
                    {
                        Warn($"Skipped {file.Name}: file/count/16 MiB bundle limit.");
                        continue;
                    }
                    byte[] bytes;
                    try
                    {
                        using var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);
                        bytes = new byte[(int)file.Length];
                        source.ReadExactly(bytes);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        Warn($"Skipped {file.Name}: {exception.Message}");
                        continue;
                    }
                    using (var target = archive.CreateEntry(file.Name, CompressionLevel.Fastest).Open()) target.Write(bytes);
                    remaining -= bytes.Length;
                    included++;
                }
                using (var writer = new StreamWriter(archive.CreateEntry("diagnostics.txt", CompressionLevel.Fastest).Open(),
                    new UTF8Encoding(false))) writer.Write(report);
                using (var writer = new StreamWriter(archive.CreateEntry("export-summary.txt", CompressionLevel.Fastest).Open(),
                    new UTF8Encoding(false)))
                {
                    writer.WriteLine($"Included {included} files; {issueCount} collection issues. Newest discovered files first.");
                    writer.WriteLine("Limits: 64 files, 2 MiB/file, 16 MiB total input; 256 entries, 32 directories, depth 3.");
                    foreach (var issue in issues) writer.WriteLine(issue);
                    if (issueCount > issues.Count) writer.WriteLine($"{issueCount - issues.Count} additional issues omitted.");
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partialPath, path);
        }
        catch
        {
            try { if (partialCreated) File.Delete(partialPath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            throw;
        }
        DiagnosticFileRetention.PruneLogBundles(exportDirectory);
        return path;
    }
}
