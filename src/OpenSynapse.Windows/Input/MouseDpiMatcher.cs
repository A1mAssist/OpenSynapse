namespace OpenSynapse.Windows.Input;

internal enum MouseDpiMatcherSide
{
    Target,
    Source,
}

internal enum MouseDpiMatcherState
{
    Collecting,
    Completed,
    Insufficient,
    OutOfRange,
    TimedOut,
    Stopped,
}

internal readonly record struct MouseDpiMatcherSnapshot(
    MouseDpiMatcherState State,
    int ProgressPercent,
    long Traveled,
    long Required,
    int CurrentDpi,
    int? SuggestedDpi,
    string TargetIdentity,
    string SourceIdentity,
    bool TargetHasMovement,
    bool SourceHasMovement);

/// <summary>
/// Pure implementation of 00C0/6120's DPI matcher. Movement is matched by physical
/// device identity (not ProductId), positive X counts are accumulated from the
/// target in 100-sample chunks, and the final suggestion uses the overlapping
/// first/last timestamp window of both devices.
/// </summary>
internal sealed class MouseDpiMatcherSession
{
    private readonly record struct Movement(long TimeMilliseconds, int DeltaX);

    private readonly List<Movement> _targetEvents = [];
    private readonly List<Movement> _sourceEvents = [];
    private readonly List<Movement> _targetBuffer = [];
    private readonly int _minimumDpi;
    private readonly int _maximumDpi;
    private long _traveled;
    private long? _stopTime;
    private MouseDpiMatcherState _state = MouseDpiMatcherState.Collecting;
    private int? _suggestedDpi;

    public MouseDpiMatcherSession(
        string targetIdentity,
        string sourceIdentity,
        int currentDpi,
        int minimumDpi,
        int maximumDpi)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        if (StringComparer.OrdinalIgnoreCase.Equals(targetIdentity, sourceIdentity))
        {
            throw new ArgumentException("The target and reference mouse must be different physical devices.");
        }
        if (currentDpi <= 0 || minimumDpi <= 0 || maximumDpi < minimumDpi)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentDpi), "DPI matcher bounds must be positive and ordered.");
        }

        TargetIdentity = targetIdentity;
        SourceIdentity = sourceIdentity;
        CurrentDpi = currentDpi;
        _minimumDpi = minimumDpi;
        _maximumDpi = maximumDpi;
        Required = checked(5L * currentDpi);
    }

    public string TargetIdentity { get; }
    public string SourceIdentity { get; }
    public int CurrentDpi { get; }
    public long Required { get; }
    public bool IsFinished => _state != MouseDpiMatcherState.Collecting;

    public MouseDpiMatcherSnapshot Snapshot => new(
        _state,
        ProgressPercent(),
        _traveled,
        Required,
        CurrentDpi,
        _suggestedDpi,
        TargetIdentity,
        SourceIdentity,
        _targetEvents.Count > 0,
        _sourceEvents.Count > 0);

    public MouseDpiMatcherSnapshot AddMovement(string deviceIdentity, int deltaX, long timeMilliseconds)
    {
        if (IsFinished || string.IsNullOrWhiteSpace(deviceIdentity))
        {
            return Snapshot;
        }

        if (StringComparer.OrdinalIgnoreCase.Equals(deviceIdentity, TargetIdentity))
        {
            Append(_targetEvents, new Movement(timeMilliseconds, deltaX));
            _targetBuffer.Add(new Movement(timeMilliseconds, deltaX));
            Drain();
        }
        else if (StringComparer.OrdinalIgnoreCase.Equals(deviceIdentity, SourceIdentity))
        {
            Append(_sourceEvents, new Movement(timeMilliseconds, deltaX));
            // Razer invokes k() after every mouse event, so the reference side can
            // unblock a target buffer that was waiting for the first source sample.
            Drain();
            TryCompleteThreshold();
        }

        return Snapshot;
    }

    public MouseDpiMatcherSnapshot NotifyIdle(MouseDpiMatcherSide side)
    {
        if (IsFinished)
        {
            return Snapshot;
        }

        var hasBothSides = _targetEvents.Count > 0 && _sourceEvents.Count > 0;
        _state = hasBothSides && _traveled > 0
            ? MouseDpiMatcherState.TimedOut
            : MouseDpiMatcherState.Insufficient;
        return Snapshot;
    }

    public MouseDpiMatcherSnapshot Stop()
    {
        if (!IsFinished)
        {
            _state = MouseDpiMatcherState.Stopped;
        }
        return Snapshot;
    }

    private static void Append(List<Movement> events, Movement movement)
    {
        if (events.Count > 0 && movement.TimeMilliseconds < events[^1].TimeMilliseconds)
        {
            return;
        }
        events.Add(movement);
    }

    private void Drain()
    {
        if (_targetEvents.Count == 0 || _sourceEvents.Count == 0 || _targetBuffer.Count == 0)
        {
            return;
        }

        var minimumStart = Math.Max(_targetEvents[0].TimeMilliseconds, _sourceEvents[0].TimeMilliseconds);
        while (_targetBuffer.Count > 0 && !IsFinished)
        {
            var take = Math.Min(100, _targetBuffer.Count);
            long chunkTravel = 0;
            long chunkLastTime = _targetBuffer[take - 1].TimeMilliseconds;
            for (var index = 0; index < take; index++)
            {
                var sample = _targetBuffer[index];
                if (sample.DeltaX > 0 && sample.TimeMilliseconds >= minimumStart)
                {
                    chunkTravel += sample.DeltaX;
                }
            }
            _targetBuffer.RemoveRange(0, take);
            _traveled += chunkTravel;
            if (_stopTime is null && _traveled > Required)
            {
                _stopTime = chunkLastTime;
            }
            TryCompleteThreshold();
        }
    }

    private void TryCompleteThreshold()
    {
        if (IsFinished || _targetEvents.Count == 0 || _sourceEvents.Count == 0 ||
            _traveled < Required)
        {
            return;
        }
        var sourceLast = _sourceEvents[^1].TimeMilliseconds;
        if (_stopTime is { } stopTime && stopTime > sourceLast)
        {
            return;
        }

        var windowStart = Math.Max(_targetEvents[0].TimeMilliseconds, _sourceEvents[0].TimeMilliseconds);
        var windowEnd = Math.Min(_targetEvents[^1].TimeMilliseconds, _sourceEvents[^1].TimeMilliseconds);
        if (windowEnd < windowStart)
        {
            return;
        }
        long targetSum = 0;
        long sourceSum = 0;
        foreach (var sample in _targetEvents)
        {
            if (sample.DeltaX > 0 &&
                sample.TimeMilliseconds >= windowStart && sample.TimeMilliseconds <= windowEnd)
            {
                targetSum += sample.DeltaX;
            }
        }
        foreach (var sample in _sourceEvents)
        {
            if (sample.DeltaX > 0 &&
                sample.TimeMilliseconds >= windowStart && sample.TimeMilliseconds <= windowEnd)
            {
                sourceSum += sample.DeltaX;
            }
        }

        if (targetSum <= 0 || sourceSum <= 0)
        {
            // The threshold was reached before the two sample streams overlapped
            // with positive travel. Keep collecting so a later overlapping event
            // can produce a suggestion; idle timeout still ends a stalled session.
            return;
        }

        var raw = (sourceSum / (double)targetSum) * CurrentDpi;
        if (!double.IsFinite(raw))
        {
            _state = MouseDpiMatcherState.Insufficient;
            return;
        }
        var rounded = (long)Math.Floor(raw + 0.5d);
        if (rounded < _minimumDpi || rounded > _maximumDpi || rounded > int.MaxValue)
        {
            _state = MouseDpiMatcherState.OutOfRange;
            return;
        }

        _suggestedDpi = (int)rounded;
        _state = MouseDpiMatcherState.Completed;
    }

    private int ProgressPercent() =>
        Required <= 0 ? 0 : (int)Math.Clamp(
            Math.Round(_traveled / (double)Required * 100d),
            0d,
            _state == MouseDpiMatcherState.Completed ? 100d : 99d);
}
