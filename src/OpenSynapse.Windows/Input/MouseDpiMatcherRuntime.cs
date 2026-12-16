using OpenSynapse.Windows.Devices;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace OpenSynapse.Windows.Input;

internal readonly record struct MouseDpiMatcherMovement(
    string DeviceIdentity,
    int DeltaX,
    long TimeMilliseconds);

internal interface IMouseDpiMovementSource
{
    IDisposable Subscribe(Action<MouseDpiMatcherMovement> handler);
}

internal sealed class RawInputMouseMovementSource : IMouseDpiMovementSource
{
    private readonly ConcurrentDictionary<string, string> _identities =
        new(StringComparer.OrdinalIgnoreCase);

    public IDisposable Subscribe(Action<MouseDpiMatcherMovement> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RawInputRouter.Subscribe(frame =>
        {
            if (!frame.IsMouse ||
                string.IsNullOrWhiteSpace(frame.DevicePath) ||
                (frame.DeltaX == 0 && frame.DeltaY == 0))
            {
                return;
            }

            if (!_identities.TryGetValue(frame.DevicePath, out var identity))
            {
                identity = RazerDpiMatcherIdentity.Resolve(frame.DevicePath);
                // Cache only stable PnP identities: a path fallback may become a
                // container/usb-parent key once the device node is readable.
                if (!string.IsNullOrWhiteSpace(identity) &&
                    (identity.StartsWith("container:", StringComparison.OrdinalIgnoreCase) ||
                     identity.StartsWith("usb-parent:", StringComparison.OrdinalIgnoreCase)))
                {
                    _identities.TryAdd(frame.DevicePath, identity);
                }
            }
            if (string.IsNullOrWhiteSpace(identity))
            {
                return;
            }
            handler(new MouseDpiMatcherMovement(
                identity,
                frame.DeltaX,
                (long)(Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency)));
        }, includeMouse: true);
    }
}

internal static class RazerDpiMatcherIdentity
{
    public static string Resolve(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return string.Empty;
        }
        try
        {
            var identity = RazerFilterInfBinder.TryGetHidRegistryInstanceId(devicePath) is { } instanceId
                ? WindowsHidDiscovery.GetDeviceIdentity(instanceId)
                : default;
            return WindowsHidDiscovery.GetPhysicalDeviceKey(
                devicePath,
                Guid.TryParse(identity.ContainerId, out var container) ? container : null,
                identity.UsbParentDeviceId);
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Connects the pure matcher session to Raw Input, resets a 500 ms idle timer per
/// side, and guarantees the input subscription and both timers are released on
/// completion, timeout, explicit stop, or disposal.
/// </summary>
internal sealed class MouseDpiMatcherRuntime : IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMilliseconds(500);
    private readonly object _gate = new();
    private readonly MouseDpiMatcherSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly Action<MouseDpiMatcherSnapshot> _changed;
    private IDisposable? _subscription;
    private ITimer? _targetTimer;
    private ITimer? _sourceTimer;
    private bool _finished;
    private int _disposed;

    public MouseDpiMatcherRuntime(
        string targetIdentity,
        string sourceIdentity,
        int currentDpi,
        int minimumDpi,
        int maximumDpi,
        IMouseDpiMovementSource? movementSource = null,
        TimeProvider? timeProvider = null,
        Action<MouseDpiMatcherSnapshot>? changed = null)
    {
        _session = new MouseDpiMatcherSession(
            targetIdentity, sourceIdentity, currentDpi, minimumDpi, maximumDpi);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _changed = changed ?? (_ => { });
        var source = movementSource ?? new RawInputMouseMovementSource();
        _targetTimer = _timeProvider.CreateTimer(
            _ => OnIdle(MouseDpiMatcherSide.Target), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _sourceTimer = _timeProvider.CreateTimer(
            _ => OnIdle(MouseDpiMatcherSide.Source), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _subscription = source.Subscribe(OnMovement);
    }

    public MouseDpiMatcherSnapshot Snapshot
    {
        get
        {
            lock (_gate) return _session.Snapshot;
        }
    }

    public MouseDpiMatcherSnapshot Stop()
    {
        MouseDpiMatcherSnapshot snapshot;
        lock (_gate)
        {
            snapshot = _session.Stop();
            FinishLocked();
        }
        _changed(snapshot);
        return snapshot;
    }

    private void OnMovement(MouseDpiMatcherMovement movement)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        MouseDpiMatcherSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_finished) return;
            var isTarget = StringComparer.OrdinalIgnoreCase.Equals(
                movement.DeviceIdentity, _session.TargetIdentity);
            var isSource = StringComparer.OrdinalIgnoreCase.Equals(
                movement.DeviceIdentity, _session.SourceIdentity);
            if (!isTarget && !isSource)
            {
                return;
            }

            // Use the movement's timestamp when supplied by tests; monotonic system
            // Raw Input frames carry their own millisecond counter.
            var time = movement.TimeMilliseconds > 0
                ? movement.TimeMilliseconds
                : _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            var updated = _session.AddMovement(movement.DeviceIdentity, movement.DeltaX, time);
            snapshot = updated;
            // Razer only arms its 500 ms timeout once both mice have supplied events.
            // A single mouse moving alone must not end the session as insufficient.
            if (updated.TargetHasMovement && updated.SourceHasMovement)
            {
                (isTarget ? _targetTimer : _sourceTimer)?.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            }
            if (_session.IsFinished)
            {
                FinishLocked();
            }
        }
        if (snapshot is { } value) _changed(value);
    }

    private void OnIdle(MouseDpiMatcherSide side)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        MouseDpiMatcherSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_finished) return;
            snapshot = _session.NotifyIdle(side);
            FinishLocked();
        }
        if (snapshot is { } value) _changed(value);
    }

    private void FinishLocked()
    {
        if (_finished) return;
        _finished = true;
        _subscription?.Dispose();
        _subscription = null;
        _targetTimer?.Dispose();
        _targetTimer = null;
        _sourceTimer?.Dispose();
        _sourceTimer = null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        lock (_gate)
        {
            FinishLocked();
        }
    }
}
