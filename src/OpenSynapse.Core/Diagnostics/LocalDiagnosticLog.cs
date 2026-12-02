using System.Collections.Concurrent;
using System.Diagnostics;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Diagnostics;

public sealed partial class LocalDiagnosticLog
{
    public const long DefaultMaxFileBytes = 1024 * 1024;
    public const int DefaultRingBufferLines = 512;
    private static readonly ConcurrentDictionary<string, SharedWriter> Writers =
        new(StringComparer.OrdinalIgnoreCase);

    public static LocalDiagnosticLog Default { get; } = new();

    static LocalDiagnosticLog() =>
        AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushAll();

    /// <summary>
    /// Successful HID requests are normally silent: a 60 Hz frame pump would otherwise
    /// append two lines per row. Set OPENSSYNAPSE_HID_TRACE=1 to opt in.
    /// </summary>
    public static bool TraceSuccessfulHidRequests { get; } =
        string.Equals(
            Environment.GetEnvironmentVariable("OPENSSYNAPSE_HID_TRACE"),
            "1",
            StringComparison.Ordinal);

    private readonly object _gate = new();
    private readonly SharedWriter _writer;
    private readonly int _ringBufferLines;
    private readonly DiagnosticLogLevel _minimumLevel;
    private readonly Queue<string> _recentLines = new();

    public LocalDiagnosticLog(
        string? filePath = null,
        long maxFileBytes = DefaultMaxFileBytes,
        DiagnosticLogLevel? minimumLevel = null,
        int ringBufferLines = DefaultRingBufferLines)
    {
        if (maxFileBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        }
        if (ringBufferLines <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ringBufferLines));
        }

        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? AppDataPaths.Combine("logs", "opensynapse.log")
            : Path.GetFullPath(filePath);
        PreviousFilePath = $"{FilePath}.previous";
        _writer = Writers.GetOrAdd(FilePath, path => new SharedWriter(path, maxFileBytes));
        _writer.LimitFileSize(maxFileBytes);
        _ringBufferLines = ringBufferLines;
        _minimumLevel = minimumLevel ?? ReadMinimumLevel();
    }

    public string FilePath { get; }

    public string PreviousFilePath { get; }

    public bool TryWrite(string source, string message) =>
        TryWrite(DiagnosticLogLevel.Info, source, message);

    /// <summary>True means queued, not persisted. Filtered or saturated writes return false.</summary>
    public bool TryWrite(DiagnosticLogLevel level, string source, string message)
    {
        if (level < _minimumLevel ||
            string.IsNullOrWhiteSpace(source) ||
            string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var line = $"{DateTimeOffset.Now:O} [{level.ToString().ToUpperInvariant()}] " +
            $"[{SingleLine(source, 128)}] {SingleLine(message, 8192)}{Environment.NewLine}";

        lock (_gate)
        {
            _recentLines.Enqueue(line.TrimEnd());
            while (_recentLines.Count > _ringBufferLines)
            {
                _recentLines.Dequeue();
            }
        }
        return _writer.Enqueue(line);
    }

    public bool Flush(TimeSpan? timeout = null) =>
        _writer.Flush(timeout ?? TimeSpan.FromSeconds(2));

    public static bool FlushAll(TimeSpan? timeout = null)
    {
        var budget = timeout ?? TimeSpan.FromSeconds(2);
        var started = Stopwatch.GetTimestamp();
        var succeeded = true;
        foreach (var writer in Writers.Values)
        {
            var remaining = budget - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) return false;
            succeeded &= writer.Flush(remaining);
        }
        return succeeded;
    }

    public IReadOnlyList<string> SnapshotRecentLines()
    {
        lock (_gate)
        {
            return _recentLines.ToArray();
        }
    }

    public static DiagnosticLogLevel ReadMinimumLevel()
    {
        var configured = Environment.GetEnvironmentVariable("OPENSSYNAPSE_LOG_LEVEL");
        return Enum.TryParse<DiagnosticLogLevel>(configured, ignoreCase: true, out var level)
            ? level
            : DiagnosticLogLevel.Info;
    }

    private static string SingleLine(string value, int maxLength) =>
        (value.Length > maxLength ? value[..maxLength] + " [truncated]" : value)
            .Replace("\r\n", " | ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
}
