namespace OpenSynapse.Windows.Input;

internal enum MonitorStandButtonPress
{
    Short,
    Long,
}

/// <summary>
/// The physical button on Monitor Stand Chroma (0F59/0F5A) has mutually
/// exclusive short and 3000 ms long actions. A long press that has fired never
/// also emits a short press on release; cancellation on disconnect emits
/// neither.
/// </summary>
internal sealed class MonitorStandButtonStateMachine : IDisposable
{
    private sealed class Hold
    {
        internal Hold(long generation)
        {
            Generation = generation;
            Cancellation = new CancellationTokenSource();
        }

        internal long Generation { get; }
        internal CancellationTokenSource Cancellation { get; }
    }

    private readonly object _gate = new();
    private readonly TimeSpan _longPressDuration;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private Hold? _hold;
    private long _generation;
    private bool _isDown;
    private bool _longFired;
    private bool _disposed;

    internal MonitorStandButtonStateMachine(
        TimeSpan? longPressDuration = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _longPressDuration = longPressDuration ?? TimeSpan.FromMilliseconds(3000);
        if (_longPressDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(longPressDuration));
        _delay = delay ?? ((duration, token) => Task.Delay(duration, token));
    }

    internal event Action<MonitorStandButtonPress>? Triggered;
    internal event Action<Exception>? Faulted;
    internal bool IsDown
    {
        get
        {
            lock (_gate) return _isDown;
        }
    }

    internal void KeyDown()
    {
        Hold? retired = null;
        Hold hold;
        lock (_gate)
        {
            if (_disposed || _isDown) return;
            _isDown = true;
            _longFired = false;
            _generation++;
            retired = _hold;
            hold = _hold = new Hold(_generation);
        }
        retired?.Cancellation.Cancel();
        _ = RunTimerAsync(hold);
    }

    internal void KeyUp()
    {
        Hold? hold;
        var shortPress = false;
        lock (_gate)
        {
            if (_disposed || !_isDown) return;
            _isDown = false;
            hold = _hold;
            _hold = null;
            _generation++;
            if (!_longFired)
            {
                shortPress = true;
            }
            _longFired = false;
        }
        hold?.Cancellation.Cancel();
        if (shortPress) Raise(MonitorStandButtonPress.Short);
    }

    internal void Cancel()
    {
        Hold? hold;
        lock (_gate)
        {
            hold = _hold;
            _hold = null;
            _isDown = false;
            _longFired = false;
            _generation++;
        }
        hold?.Cancellation.Cancel();
    }

    private async Task RunTimerAsync(Hold hold)
    {
        var fireLong = false;
        try
        {
            await _delay(_longPressDuration, hold.Cancellation.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (!_disposed && _isDown &&
                    !hold.Cancellation.IsCancellationRequested &&
                    _generation == hold.Generation &&
                    ReferenceEquals(_hold, hold))
                {
                    _longFired = true;
                    fireLong = true;
                }
            }
        }
        catch (OperationCanceledException) when (hold.Cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Faulted?.Invoke(exception);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_hold, hold))
                {
                    _hold = null;
                }
            }
        }

        if (fireLong)
        {
            Raise(MonitorStandButtonPress.Long);
        }
    }

    private void Raise(MonitorStandButtonPress press)
    {
        try
        {
            Triggered?.Invoke(press);
        }
        catch (Exception exception)
        {
            Faulted?.Invoke(exception);
        }
    }

    public void Dispose()
    {
        Hold? hold;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            hold = _hold;
            _hold = null;
            _isDown = false;
            _longFired = false;
            _generation++;
        }
        hold?.Cancellation.Cancel();
    }
}
