using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace OpenSynapse.Core.Diagnostics;

public sealed partial class LocalDiagnosticLog
{
    private sealed class SharedWriter(string path, long maxFileBytes)
    {
        private const int QueueCapacity = 1024;
        private const int BatchSize = 128;
        private readonly object _queueGate = new();
        private readonly object _writeGate = new();
        private readonly Queue<string> _pending = new();
        // A path-derived mutex also serializes rotation across processes and Windows sessions.
        private readonly string _mutexName = @"Global\OpenSynapse.Log." +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        private long _maxFileBytes = maxFileBytes;
        private long _dropped;
        private bool _scheduled;
        private bool _lastWriteSucceeded = true;

        public void LimitFileSize(long limit)
        {
            lock (_queueGate) _maxFileBytes = Math.Min(_maxFileBytes, limit);
        }

        public bool Enqueue(string line)
        {
            lock (_queueGate)
            {
                if (_pending.Count >= QueueCapacity)
                {
                    _dropped++;
                    return false;
                }
                _pending.Enqueue(line);
                if (!_scheduled)
                {
                    _scheduled = true;
                    _ = Task.Run(DrainAsync);
                }
                return true;
            }
        }

        private async Task DrainAsync()
        {
            await Task.Delay(25).ConfigureAwait(false);
            while (true)
            {
                bool succeeded;
                lock (_writeGate)
                {
                    WriteBatch(BatchSize);
                    succeeded = _lastWriteSucceeded;
                }
                if (!succeeded) await Task.Delay(250).ConfigureAwait(false);
                lock (_queueGate)
                {
                    if (_pending.Count != 0 || _dropped != 0) continue;
                    _scheduled = false;
                    return;
                }
            }
        }

        public bool Flush(TimeSpan timeout)
        {
            var started = Stopwatch.GetTimestamp();
            if (timeout < TimeSpan.Zero || !Monitor.TryEnter(_writeGate, timeout)) return false;
            try
            {
                int remaining;
                lock (_queueGate) remaining = _pending.Count;
                var succeeded = _lastWriteSucceeded;
                do
                {
                    var count = Math.Min(remaining, BatchSize);
                    var budget = timeout - Stopwatch.GetElapsedTime(started);
                    if (budget <= TimeSpan.Zero) return false;
                    WriteBatch(count, budget < TimeSpan.FromMilliseconds(500) ? budget : TimeSpan.FromMilliseconds(500));
                    succeeded &= _lastWriteSucceeded;
                    remaining -= count;
                } while (remaining > 0);
                return succeeded;
            }
            finally
            {
                Monitor.Exit(_writeGate);
            }
        }

        private void WriteBatch(int count, TimeSpan? mutexTimeout = null)
        {
            lock (_queueGate)
            {
                if (_pending.Count == 0 && _dropped == 0) return;
            }

            try
            {
                using var mutex = new Mutex(false, _mutexName);
                var owned = false;
                try
                {
                    try { owned = mutex.WaitOne(mutexTimeout ?? TimeSpan.FromMilliseconds(500)); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        _lastWriteSucceeded = false;
                        return;
                    }
                    // A mutex timeout must leave accepted lines and overflow counts queued for retry.
                    var lines = new List<string>(count + 1);
                    long limit;
                    lock (_queueGate)
                    {
                        limit = _maxFileBytes;
                        while (lines.Count < count && _pending.TryDequeue(out var line)) lines.Add(line);
                        if (_dropped != 0)
                        {
                            lines.Add($"{DateTimeOffset.Now:O} [WARN] [diagnostic-log] Dropped {_dropped} lines: queue full.{Environment.NewLine}");
                            _dropped = 0;
                        }
                    }
                    if (lines.Count == 0) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    StreamWriter? writer = null;
                    try
                    {
                        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
                        foreach (var line in lines)
                        {
                            var bytes = Encoding.UTF8.GetByteCount(line);
                            if (length > 0 && length + bytes > limit)
                            {
                                writer?.Dispose();
                                writer = null;
                                File.Move(path, path + ".previous", overwrite: true);
                                length = 0;
                            }
                            writer ??= new StreamWriter(new FileStream(path, FileMode.Append,
                                FileAccess.Write, FileShare.Read | FileShare.Delete), new UTF8Encoding(false));
                            writer.Write(line);
                            length += bytes;
                        }
                    }
                    finally { writer?.Dispose(); }
                    _lastWriteSucceeded = true;
                }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException or WaitHandleCannotBeOpenedException or
                System.Security.SecurityException)
            {
                _lastWriteSucceeded = false;
            }
        }
    }
}
