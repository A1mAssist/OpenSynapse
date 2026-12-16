namespace OpenSynapse.Windows.Devices;

public enum RazerOledLiveState
{
    Stopped,
    Running,
    Retrying,
    Faulted,
}

public sealed record RazerOledLiveStatus(
    RazerOledLiveState State,
    int ConsecutiveFailures = 0,
    string? Error = null,
    TimeSpan? RetryDelay = null);

/// <summary>
/// Default-off periodic publisher used by the OLED live system information and audio
/// meter transports. A publish is never started until StartAsync is called. Failures
/// back off exponentially and stop after a bounded number of consecutive errors so a
/// disconnected device cannot leave a polling loop behind.
/// </summary>
public sealed class RazerOledLivePublisher : IAsyncDisposable
{
    private readonly Func<CancellationToken, ValueTask> _publishOnce;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _initialBackoff;
    private readonly TimeSpan _maximumBackoff;
    private readonly int _maxConsecutiveFailures;
    private readonly Action<RazerOledLiveStatus>? _statusChanged;
    private readonly Action<string>? _diagnostic;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delayAsync;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _sync = new();
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private volatile bool _running;
    private bool _disposed;

    public RazerOledLivePublisher(
        Func<CancellationToken, ValueTask> publishOnce,
        TimeSpan interval,
        Action<RazerOledLiveStatus>? statusChanged = null,
        int maxConsecutiveFailures = 5,
        TimeSpan? initialBackoff = null,
        TimeSpan? maximumBackoff = null,
        Action<string>? diagnostic = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _publishOnce = publishOnce ?? throw new ArgumentNullException(nameof(publishOnce));
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));
        if (maxConsecutiveFailures < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConsecutiveFailures));
        _interval = interval;
        _initialBackoff = initialBackoff ?? interval;
        _maximumBackoff = maximumBackoff ?? TimeSpan.FromSeconds(30);
        if (_initialBackoff <= TimeSpan.Zero ||
            _maximumBackoff < _initialBackoff)
        {
            throw new ArgumentOutOfRangeException(nameof(initialBackoff));
        }
        _maxConsecutiveFailures = maxConsecutiveFailures;
        _statusChanged = statusChanged;
        _diagnostic = diagnostic;
        _delayAsync = delayAsync;
    }

    public bool IsRunning => _running;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running) return;
            await CleanupWorkerLockedAsync().ConfigureAwait(false);
            var stop = new CancellationTokenSource();
            lock (_sync)
            {
                _stop = stop;
                _running = true;
                _worker = Task.Run(() => PublishLoopAsync(stop.Token), CancellationToken.None);
            }
            Notify(new RazerOledLiveStatus(RazerOledLiveState.Running));
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_disposed) return;
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanupWorkerLockedAsync().ConfigureAwait(false);
            if (_disposed) return;
            _running = false;
            Notify(new RazerOledLiveStatus(RazerOledLiveState.Stopped));
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanupWorkerLockedAsync().ConfigureAwait(false);
            _disposed = true;
        }
        finally { _lifecycle.Release(); }
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await _publishOnce(cancellationToken).ConfigureAwait(false);
                    if (failures > 0)
                    {
                        failures = 0;
                        Notify(new RazerOledLiveStatus(RazerOledLiveState.Running));
                    }
                    await DelayAsync(_interval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    failures++;
                    _diagnostic?.Invoke(
                        $"OLED live publisher failure #{failures}: {exception.Message}");
                    if (failures >= _maxConsecutiveFailures)
                    {
                        _running = false;
                        Notify(new RazerOledLiveStatus(
                            RazerOledLiveState.Faulted,
                            failures,
                            exception.Message));
                        return;
                    }

                    var exponent = Math.Min(failures - 1, 20);
                    var ticks = _initialBackoff.Ticks * Math.Pow(2, exponent);
                    var retry = TimeSpan.FromTicks(
                        checked((long)Math.Min(ticks, _maximumBackoff.Ticks)));
                    Notify(new RazerOledLiveStatus(
                        RazerOledLiveState.Retrying,
                        failures,
                        exception.Message,
                        retry));
                    await DelayAsync(retry, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _running = false;
        }
    }

    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        _delayAsync is not null
            ? _delayAsync(delay, cancellationToken)
            : Task.Delay(delay, cancellationToken);

    private async Task CleanupWorkerLockedAsync()
    {
        CancellationTokenSource? stop;
        Task? worker;
        lock (_sync)
        {
            stop = _stop;
            worker = _worker;
            _stop = null;
            _worker = null;
            _running = false;
        }
        if (stop is null) return;
        stop.Cancel();
        if (worker is not null)
        {
            try
            {
                await worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        stop.Dispose();
        stop = null;
    }

    private void Notify(RazerOledLiveStatus status)
    {
        if (_statusChanged is null) return;
        try { _statusChanged(status); }
        catch (Exception exception) { _diagnostic?.Invoke($"OLED live status callback failed: {exception.Message}"); }
    }
}
