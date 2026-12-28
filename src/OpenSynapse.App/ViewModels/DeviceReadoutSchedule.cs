using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

internal enum DeviceReadoutKind { Skip, Live, Full }

internal sealed class DeviceReadoutSchedule
{
    private int _snapshotRequested;
    private long? _lastSnapshotStart;
    internal volatile bool SamplingEnabled = true;
    internal volatile bool DiagnosticsVisible;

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
        return full ? DeviceReadoutKind.Full : DeviceReadoutKind.Live;
    }
}
