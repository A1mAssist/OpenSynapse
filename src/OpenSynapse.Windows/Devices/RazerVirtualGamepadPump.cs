using System.Diagnostics;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Serialises virtual-controller access onto one worker so the HID reader never
/// waits for ViGEm or a missing driver. Rapid analog reports coalesce to the
/// latest state and are paced to the backend's declared output rate.
/// </summary>
internal sealed class RazerVirtualGamepadPump : IAsyncDisposable
{
    private readonly IRazerVirtualGamepadOutput _output;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly Task _worker;
    private readonly int _rateHz;
    private readonly long _minimumIntervalTicks;

    private readonly List<TaskCompletionSource> _waiters = [];
    private RazerVirtualGamepadState _latestState = RazerVirtualGamepadState.Neutral;
    private RazerVirtualGamepadStatus _status;
    private bool _stateDirty;
    private bool _inFlight;
    private bool _disconnectRequested;
    private bool _connected;
    private bool _faulted;
    private bool _stopRequested;
    private bool _disposed;
    private long _lastSubmitTimestamp;

    internal RazerVirtualGamepadPump(IRazerVirtualGamepadOutput output)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _rateHz = Math.Clamp(output.MaxOutputRateHz > 0 ? output.MaxOutputRateHz : 120, 1, 1000);
        _minimumIntervalTicks = Math.Max(1L, Stopwatch.Frequency / _rateHz);
        _status = RazerVirtualGamepadStatus.Idle(output.BackendName);
        _worker = Task.Run(WorkerLoop);
    }

    internal event Action<RazerVirtualGamepadStatus>? StatusChanged;

    internal RazerVirtualGamepadStatus Status
    {
        get { lock (_sync) return _status; }
    }

    /// <summary>Non-blocking latest-frame handoff from the HID hot path.</summary>
    internal void Publish(RazerVirtualGamepadState state)
    {
        lock (_sync)
        {
            if (_stopRequested) return;
            _latestState = state;
            _stateDirty = true;
        }
        Signal();
    }

    internal Task WaitForDeliveryAsync()
    {
        TaskCompletionSource waiter;
        lock (_sync)
        {
            if (_stopRequested || _worker.IsCompleted || (!_stateDirty && !_inFlight && !_disconnectRequested))
                return Task.CompletedTask;
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(waiter);
        }
        Signal();
        return waiter.Task;
    }

    internal Task FlushAsync(bool disconnect)
    {
        TaskCompletionSource waiter;
        lock (_sync)
        {
            if (_stopRequested || _worker.IsCompleted) return Task.CompletedTask;
            _latestState = RazerVirtualGamepadState.Neutral;
            _stateDirty = true;
            _disconnectRequested |= disconnect;
            _faulted = false;
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(waiter);
        }
        Signal();
        return waiter.Task;
    }

    private void Signal()
    {
        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* One pending signal is enough: the worker always reads the latest state. */ }
        catch (ObjectDisposedException) { }
    }

    private async Task WorkerLoop()
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync().ConfigureAwait(false);
                while (true)
                {
                    RazerVirtualGamepadState state;
                    bool disconnect;
                    bool stop;
                    List<TaskCompletionSource> waiters;
                    lock (_sync)
                    {
                        if (!_stateDirty && !_disconnectRequested || _stopRequested && !_stateDirty)
                        {
                            if (_stopRequested)
                            {
                                CompleteWaitersLocked();
                                return;
                            }
                            break;
                        }

                        state = _latestState;
                        disconnect = _disconnectRequested;
                        stop = _stopRequested;
                        _disconnectRequested = false;
                        _stateDirty = false;
                        _inFlight = true;
                        waiters = [];
                    }

                    if (disconnect)
                    {
                        DisconnectCore();
                    }
                    else
                    {
                        await PaceIfNeededAsync(state).ConfigureAwait(false);
                        SubmitCore(state);
                    }

                    lock (_sync)
                    {
                        _inFlight = false;
                        // Capture waiters only after this frame. A Publish that arrived
                        // during Submit set _stateDirty again and will be processed next.
                        waiters = _waiters.ToList();
                        _waiters.Clear();
                        if (stop)
                        {
                            CompleteWaiters(waiters);
                            _stopRequested = false;
                            return;
                        }
                        CompleteWaiters(waiters);
                    }
                }
            }
        }
        catch
        {
            lock (_sync)
            {
                _inFlight = false;
                SetStatusLocked(RazerVirtualGamepadStatus.Unavailable(
                    RazerVirtualGamepadUnavailableReason.OutputFailed,
                    "The virtual gamepad worker stopped unexpectedly."));
                CompleteWaitersLocked();
            }
        }
    }

    private async Task PaceIfNeededAsync(RazerVirtualGamepadState state)
    {
        long timestamp;
        lock (_sync)
        {
            if (!_connected || state.IsNeutral || _lastSubmitTimestamp == 0) return;
            timestamp = _lastSubmitTimestamp;
        }

        var elapsed = Stopwatch.GetTimestamp() - timestamp;
        var remaining = _minimumIntervalTicks - elapsed;
        if (remaining > 0)
        {
            var milliseconds = remaining * 1000d / Stopwatch.Frequency;
            if (milliseconds >= 0.5)
                await Task.Delay(TimeSpan.FromMilliseconds(milliseconds)).ConfigureAwait(false);
        }
    }

    private void SubmitCore(RazerVirtualGamepadState state)
    {
        bool faulted;
        lock (_sync) faulted = _faulted;
        if (faulted) return;

        bool connected;
        lock (_sync) connected = _connected;
        if (!connected)
        {
            if (state.IsNeutral) return;
            try
            {
                _output.Connect();
                lock (_sync) _connected = true;
            }
            catch (Exception exception)
            {
                Fail(Translate(exception, RazerVirtualGamepadUnavailableReason.ConnectFailed), "connect");
                return;
            }
        }

        try
        {
            _output.Submit(state);
            lock (_sync)
            {
                _lastSubmitTimestamp = Stopwatch.GetTimestamp();
                SetStatusLocked(RazerVirtualGamepadStatus.Available(_output.BackendName));
            }
        }
        catch (Exception exception)
        {
            Fail(Translate(exception, RazerVirtualGamepadUnavailableReason.OutputFailed), "submit");
            lock (_sync) _connected = false;
            try { _output.Disconnect(); }
            catch { /* The backend may already be gone. */ }
        }
    }

    private void DisconnectCore()
    {
        bool connected;
        lock (_sync)
        {
            connected = _connected;
            _connected = false;
            _faulted = false;
        }

        if (!connected) return;

        try
        {
            _output.Submit(RazerVirtualGamepadState.Neutral);
            _output.Disconnect();
            lock (_sync) SetStatusLocked(RazerVirtualGamepadStatus.Idle(_output.BackendName));
        }
        catch (Exception exception)
        {
            try { _output.Disconnect(); }
            catch { /* Best effort cleanup after a failed neutral report. */ }
            Fail(Translate(exception, RazerVirtualGamepadUnavailableReason.OutputFailed), "disconnect");
        }
    }

    private void Fail(RazerVirtualGamepadUnavailableException exception, string operation)
    {
        lock (_sync)
        {
            _faulted = true;
            _connected = false;
            SetStatusLocked(RazerVirtualGamepadStatus.Unavailable(
                exception.Reason,
                string.IsNullOrWhiteSpace(exception.Message)
                    ? $"Virtual gamepad {operation} failed."
                    : exception.Message));
        }
    }

    private static RazerVirtualGamepadUnavailableException Translate(
        Exception exception,
        RazerVirtualGamepadUnavailableReason fallback)
    {
        if (exception is RazerVirtualGamepadUnavailableException unavailable) return unavailable;
        return new RazerVirtualGamepadUnavailableException(
            fallback,
            string.IsNullOrWhiteSpace(exception.Message) ? fallback.ToString() : exception.Message,
            exception);
    }

    private void SetStatusLocked(RazerVirtualGamepadStatus status)
    {
        if (_status == status) return;
        _status = status;
        var handler = StatusChanged;
        if (handler is null) return;
        try { handler(status); }
        catch { /* Status observers must not break output delivery. */ }
    }

    private void CompleteWaitersLocked()
    {
        if (_waiters.Count == 0) return;
        var waiters = _waiters.ToArray();
        _waiters.Clear();
        foreach (var waiter in waiters) waiter.TrySetResult();
    }

    private static void CompleteWaiters(IEnumerable<TaskCompletionSource> waiters)
    {
        foreach (var waiter in waiters) waiter.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await FlushAsync(disconnect: true).ConfigureAwait(false);
        lock (_sync) _stopRequested = true;
        Signal();
        try { await _worker.ConfigureAwait(false); }
        catch { /* Shutdown is best effort. */ }
        try { _output.Dispose(); }
        catch { }
        _signal.Dispose();
    }
}
