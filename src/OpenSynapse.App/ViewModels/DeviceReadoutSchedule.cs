using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

internal enum DeviceReadoutKind { Skip, Live, Full }

internal sealed class DeviceReadoutSchedule
{
    private int _snapshotRequested;
    private int _pollRequested;
    private long? _lastPoll;
    private long? _lastSnapshotStart;
    private long? _lastSettingsStart;
    internal volatile bool SamplingEnabled = true;
    internal volatile bool DiagnosticsVisible;
    internal volatile bool BladeVisible;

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
        if (!(DiagnosticsVisible || BladeVisible) || _lastSettingsStart is long last && now - last < 1_000)
            return false;
        _lastSettingsStart = now;
        return true;
    }

    internal void RequestSnapshot() => Interlocked.Exchange(ref _snapshotRequested, 1);

    internal bool TryEnterPoll(DeviceOperationGate gate, bool ioAvailable, CancellationToken token) =>
        SamplingEnabled && ioAvailable && !token.IsCancellationRequested && gate.Wait(0);

    // Called under the operation gate, immediately before entering the reader. Never
    // acknowledge on completion: the UI may have requested another snapshot meanwhile.
    internal DeviceReadoutKind BeginRead(
        IReadOnlyList<DeviceDescriptor> devices, long now, bool ioAvailable,
        bool requireFull, bool retryFull, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ioAvailable || !requireFull && !SamplingEnabled) return DeviceReadoutKind.Skip;

        // Discovery still resets reader validation when all base devices disappear.
        // An empty scan or HID-only pass cannot satisfy a pending telemetry request.
        if (!devices.Any(device => device.Access == DeviceAccessState.Available &&
            device.Capability == DeviceCapabilityState.PendingValidation &&
            (DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) || device.ProtocolFamily == DeviceProtocolFamilies.Viper)))
            return requireFull ? DeviceReadoutKind.Full : DeviceReadoutKind.Skip;

        var full = requireFull || retryFull;
        if (SamplingEnabled && DiagnosticsVisible)
        {
            full |= Interlocked.Exchange(ref _snapshotRequested, 0) != 0 ||
                _lastSnapshotStart is not long last || now - last >= 30_000;
            if (full) _lastSnapshotStart = now;
        }
        if (full) _lastSettingsStart = now;
        return full ? DeviceReadoutKind.Full : DeviceReadoutKind.Live;
    }
}
