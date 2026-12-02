using System.Runtime.InteropServices;
using System.Text;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Diagnostics;

public static class CrashReportWriter
{
    public static string? TryWrite(string source, Exception exception, LocalDiagnosticLog? log)
        => TryWrite(source, exception, log, AppDataPaths.Combine("logs"));

    internal static string? TryWrite(string source, Exception exception, LocalDiagnosticLog? log, string directory)
    {
        string? path = null;
        var created = false;
        try
        {
            if (!DiagnosticFileRetention.IsSafeDirectory(directory)) return null;
            Directory.CreateDirectory(directory);
            path = Path.Combine(
                directory,
                $"crash-{DateTimeOffset.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.txt");
            var report = new StringBuilder();
            report.AppendLine("OpenSynapse crash report");
            report.AppendLine($"Time: {DateTimeOffset.Now:O}");
            report.AppendLine($"Source: {source}");
            report.AppendLine($"OS: {Environment.OSVersion}");
            report.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
            report.AppendLine($"Process: {Environment.ProcessPath}");
            report.AppendLine();
            var details = exception.ToString();
            report.AppendLine(details.Length > 64 * 1024 ? details[..(64 * 1024)] + "\n[exception truncated]" : details);
            report.AppendLine();
            report.AppendLine("Recent log:");
            log ??= LocalDiagnosticLog.Default;
            const int maxReportChars = 256 * 1024;
            var recent = new List<string>();
            var remaining = maxReportChars - report.Length;
            foreach (var line in log.SnapshotRecentLines().Reverse())
            {
                if (line.Length + Environment.NewLine.Length > remaining) break;
                recent.Add(line);
                remaining -= line.Length + Environment.NewLine.Length;
            }
            recent.Reverse();
            foreach (var line in recent) report.AppendLine(line);
            // The crash report persists the ring synchronously even when the background writer cannot drain.
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                created = true;
                var bytes = Encoding.UTF8.GetBytes(report.ToString());
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            log.TryWrite(DiagnosticLogLevel.Error, "crash-report", $"Wrote {path}");
            log.Flush();
            DiagnosticFileRetention.PruneCrashReports(directory);
            return path;
        }
        catch (Exception reportException) when (
            reportException is IOException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException)
        {
            if (created && path is not null)
            {
                try { File.Delete(path); }
                catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException) { }
            }
            return null;
        }
    }
}
