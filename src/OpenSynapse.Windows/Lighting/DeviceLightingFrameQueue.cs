using System.Diagnostics;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>One in-flight frame and one replaceable pending frame per device.</summary>
internal sealed class DeviceLightingFrameQueue(TimeSpan interval, Action<Exception>? failed = null,
    Action? recovered = null, Action<string>? diagnostic = null)
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private HighResolutionTimer? _timer;
    private TimeSpan _interval = interval;
    private Frame? _pending;
    private Frame? _latest;
    private Task? _worker;
    private bool _stopped;
    private long _lastStarted;
    private long _retryAfter;
    private long _published;
    private long _dropped;
    private long _sent;
    private long _timeouts;
    private long _lastReport = Stopwatch.GetTimestamp();
    private long _lastReportedSent;

    internal static TimeSpan IntervalFor(RazerHidDeviceDefinition device, int? framesPerSecond = null)
    {
        // rzDevice25 and rzDevice25LedMatrix are row-based keyboard protocols, also
        // used by recent keyboards. 25 fps is a conservative host policy, not an age test.
        var keyboardMatrix = Protocols.RazerHidLightingProtocol.IsKeyboardMatrix(device);
        var transportFloor = device.DeviceWait * (device.MatrixDimensions?.Rows ?? 1) +
            TimeSpan.FromMilliseconds(1);
        var ceiling = TimeSpan.FromSeconds(1d / Math.Clamp(framesPerSecond ?? 25, 10, 60));
        return keyboardMatrix && transportFloor < ceiling ? ceiling : transportFloor;
    }

    internal Task<bool> Publish(Func<CancellationToken, Task<bool>> write, CancellationToken token,
        TimeSpan? minimumInterval = null)
    {
        token.ThrowIfCancellationRequested();
        var frame = new Frame(write, token);
        lock (_gate)
        {
            if (_stopped) return Task.FromResult(false);
            Interlocked.Increment(ref _published);
            if (_pending is not null)
            {
                Interlocked.Increment(ref _dropped);
                _pending.Completion.TrySetResult(false);
            }
            if (minimumInterval is { } updated) _interval = updated;
            _pending = frame;
            _latest = frame;
            if (_worker is null || _worker.IsCompleted) _worker = Task.Run(RunAsync);
        }
        return frame.Completion.Task;
    }

    internal void RepaintLatest()
    {
        lock (_gate)
        {
            if (!_stopped && _pending is null && _latest is { } latest)
                _ = Publish(latest.Write, CancellationToken.None);
        }
    }

    internal Task<bool> RetryAsync(CancellationToken token, Action beforeRetry)
    {
        lock (_gate)
        {
            if (_stopped || _latest is null) return Task.FromResult(false);
            var latest = _latest;
            var write = latest.Write;
            var completion = Publish(async ct =>
            {
                beforeRetry();
                return await write(ct).ConfigureAwait(false);
            }, token);
            _latest = latest;
            _retryAfter = 0;
            if (_wake.CurrentCount == 0) _wake.Release();
            return completion;
        }
    }

    /// <summary>Runs a one-off device command between complete lighting frame writes.</summary>
    internal async Task<bool> RunExclusiveAsync(
        Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
                if (_stopped) return false;
            await operation(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal async Task StopAsync()
    {
        Task? worker;
        lock (_gate)
        {
            _stopped = true;
            _pending?.Completion.TrySetResult(false);
            _pending = null;
            _stop.Cancel();
            worker = _worker;
        }
        if (worker is not null) await worker.ConfigureAwait(false);
        _timer?.Dispose();
        await _writeGate.WaitAsync().ConfigureAwait(false);
        _writeGate.Release();
        ReportStatistics(force: true);
    }

    private async Task RunAsync()
    {
        var failures = 0;
        while (true)
        {
            Frame? frame = null;
            TimeSpan delay;
            var retryDelay = TimeSpan.FromMilliseconds(Interlocked.Read(ref _retryAfter) - Environment.TickCount64);
            lock (_gate)
            {
                if (_stopped || _pending is null)
                {
                    _worker = null;
                    return;
                }
                delay = _lastStarted == 0 ? TimeSpan.Zero : _interval - Stopwatch.GetElapsedTime(_lastStarted);
                if (retryDelay > delay) delay = retryDelay;
                if (delay <= TimeSpan.Zero)
                {
                    frame = _pending;
                    _pending = null;
                }
            }
            if (frame is null)
            {
                try
                {
                    // A normal timer rounds a 40 ms frame up to ~47 ms. Keep retry backoff interruptible.
                    if (retryDelay <= TimeSpan.Zero && OperatingSystem.IsWindows() &&
                        await (_timer ??= new HighResolutionTimer()).TryDelayAsync(delay, _stop.Token).ConfigureAwait(false))
                        continue;
                    await _wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), _stop.Token)
                        .ConfigureAwait(false);
                    continue;
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            }
            // Stop discards pending work but lets the complete in-flight frame finish.
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(frame.Token);
            cancellation.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                await _writeGate.WaitAsync(cancellation.Token).ConfigureAwait(false);
                bool written;
                try
                {
                    _lastStarted = Stopwatch.GetTimestamp();
                    written = await frame.Write(cancellation.Token).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }
                if (written)
                {
                    Interlocked.Increment(ref _sent);
                    recovered?.Invoke();
                    failures = 0;
                    Interlocked.Exchange(ref _retryAfter, 0);
                }
                frame.Completion.TrySetResult(true);
            }
            catch (OperationCanceledException) when (frame.Token.IsCancellationRequested)
            {
                frame.Completion.TrySetResult(false);
            }
            catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception) ||
                                               exception is OperationCanceledException)
            {
                if (exception is TimeoutException or OperationCanceledException or Protocols.RazerDeviceTimeoutException)
                    Interlocked.Increment(ref _timeouts);
                Interlocked.Exchange(ref _retryAfter, Environment.TickCount64 + BackoffMilliseconds(failures));
                if (failures++ == 0) failed?.Invoke(exception);
                frame.Completion.TrySetResult(false);
                // Retain the last desired frame after a transient failure, even if
                // the game stops publishing. A newer frame always replaces it.
                lock (_gate)
                    if (!_stopped && _pending is null) _pending = frame;
            }
            catch (Exception exception)
            {
                frame.Completion.TrySetResult(false);
                failed?.Invoke(exception);
                Debug.WriteLine($"Lighting frame failed: {exception}");
            }
            ReportStatistics();
        }
    }

    internal static int BackoffMilliseconds(int failures) => Math.Min(5000, 250 << Math.Clamp(failures, 0, 5));

    private void ReportStatistics(bool force = false)
    {
        var elapsed = Stopwatch.GetElapsedTime(_lastReport);
        if (!force && elapsed < TimeSpan.FromSeconds(10) || Interlocked.Read(ref _published) == 0) return;
        var sent = Interlocked.Read(ref _sent);
        diagnostic?.Invoke($"output fps={(sent - _lastReportedSent) / Math.Max(0.001, elapsed.TotalSeconds):F1}, " +
            $"sent={sent}, published={Interlocked.Read(ref _published)}, dropped={Interlocked.Read(ref _dropped)}, " +
            $"timeouts={Interlocked.Read(ref _timeouts)}, intervalMs={_interval.TotalMilliseconds:F1}");
        _lastReport = Stopwatch.GetTimestamp();
        _lastReportedSent = sent;
    }

    private sealed record Frame(Func<CancellationToken, Task<bool>> Write, CancellationToken Token)
    {
        internal TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
