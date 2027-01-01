using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

internal enum DeviceReadoutKind { Skip, Live, Full }
internal sealed record HardwareSamplingDemand(bool Performance, bool Devices, bool BladeSettings, bool Diagnostics, bool Watch);

internal sealed class DeviceReadoutSchedule
{
    private int _snapshotRequested;
    private int _pollRequested;
    private long? _lastPoll;
    private long? _lastSnapshotStart;
    private long? _lastSettingsStart;
    private readonly object _pollGate = new();
    private CancellationTokenSource? _pollCancellation;
    internal sealed record Demand(bool Enabled, bool Blade, bool Diagnostics);
    private volatile Demand _demand = new(true, false, false);
    internal bool DiagnosticsVisible => _demand.Diagnostics;

    // A subscription can disappear and return with identical settings during a single read.
    internal bool SetDemand(bool enabled, bool blade, bool diagnostics)
    {
        var current = _demand;
        if (current.Enabled == enabled && current.Blade == blade && current.Diagnostics == diagnostics) return false;
        _demand = new(enabled, blade, diagnostics);
        CancelPoll();
        return true;
    }

    // The operation gate permits only one periodic read; the read owns disposal, not the pausing thread.
    internal CancellationToken BeginPoll(CancellationToken token)
    {
        lock (_pollGate)
        {
            _pollCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            return _pollCancellation.Token;
        }
    }

    internal void CancelPoll()
    {
        lock (_pollGate) _pollCancellation?.Cancel();
    }

    internal void EndPoll()
    {
        lock (_pollGate)
        {
            _pollCancellation?.Dispose();
            _pollCancellation = null;
        }
    }

    internal readonly record struct Poll(Demand Subscription, int WakeEpoch);
    internal Poll CapturePoll(int wakeEpoch) => new(_demand, wakeEpoch);
    internal bool IsCurrent(Poll poll, int wakeEpoch, bool available) =>
        available && poll.WakeEpoch == wakeEpoch && ReferenceEquals(poll.Subscription, _demand) && poll.Subscription.Enabled;

    internal bool AcceptPoll(Poll poll, DeviceReadoutKind kind, int wakeEpoch, bool available)
    {
        if (IsCurrent(poll, wakeEpoch, available)) return true;
        if (kind == DeviceReadoutKind.Full) RequestSnapshot();
        _lastSettingsStart = null;
        return false;
    }

    // Foreground events evaluate rules immediately, but must neither start another
    // hardware poll nor restart the wait for the next scheduled one.
    internal void RequestPoll() => Interlocked.Exchange(ref _pollRequested, 1);
    internal TimeSpan PollDelay(long now, TimeSpan interval) =>
        TimeSpan.FromMilliseconds(Math.Max(0, interval.TotalMilliseconds - (now - (_lastPoll ??= now))));
    internal bool TakePoll(long now, TimeSpan interval) =>
        Interlocked.Exchange(ref _pollRequested, 0) != 0 || PollDelay(now, interval) == TimeSpan.Zero;
    internal void PollCompleted(long now) => _lastPoll = now;

    // Foreground changes can also wake the watch loop. Do not issue another
    // batch for each wake, or for an overlay that only needs fan readings.
    internal bool TakeBladeSettings(long now)
    {
        var demand = _demand;
        if (!(demand.Diagnostics || demand.Blade) || _lastSettingsStart is long last && now - last < 1_000)
            return false;
        _lastSettingsStart = now;
        return true;
    }

    internal void RequestSnapshot() => Interlocked.Exchange(ref _snapshotRequested, 1);

    internal bool TryEnterPoll(DeviceOperationGate gate, bool ioAvailable, CancellationToken token) =>
        _demand.Enabled && ioAvailable && !token.IsCancellationRequested && gate.Wait(0);

    // Called under the operation gate, immediately before entering the reader. Never
    // acknowledge on completion: the UI may have requested another snapshot meanwhile.
    internal DeviceReadoutKind BeginRead(
        IReadOnlyList<DeviceDescriptor> devices, long now, bool ioAvailable,
        bool requireFull, bool retryFull, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var demand = _demand;
        if (!ioAvailable || !requireFull && !demand.Enabled) return DeviceReadoutKind.Skip;

        // Discovery still resets reader validation when all base devices disappear.
        // An empty scan or HID-only pass cannot satisfy a pending telemetry request.
        if (!devices.Any(device => device.Access == DeviceAccessState.Available &&
            device.Capability == DeviceCapabilityState.PendingValidation &&
            (DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) || device.ProtocolFamily == DeviceProtocolFamilies.Viper)))
            return requireFull ? DeviceReadoutKind.Full : DeviceReadoutKind.Skip;

        var full = requireFull || retryFull;
        if (demand.Enabled && demand.Diagnostics)
        {
            full |= Interlocked.Exchange(ref _snapshotRequested, 0) != 0 ||
                _lastSnapshotStart is not long last || now - last >= 30_000;
            if (full) _lastSnapshotStart = now;
        }
        if (full) _lastSettingsStart = now;
        return full ? DeviceReadoutKind.Full : DeviceReadoutKind.Live;
    }
}
