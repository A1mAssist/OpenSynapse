namespace OpenSynapse.Core.Devices;

public partial interface IRazerDeviceTelemetryReader
{
    ValueTask<RazerDeviceLiveTelemetry> ReadLiveAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default,
        bool readLighting = true) =>
        ValueTask.FromResult(new RazerDeviceLiveTelemetry(
            null, null, null, null, null, null, null, null, false, [], DateTimeOffset.UtcNow));

    ValueTask<RazerDeviceLiveTelemetry> ReadLiveAsync(
        IReadOnlyList<DeviceDescriptor> devices, CancellationToken cancellationToken,
        bool readLighting, bool readBladeSettings) => ReadLiveAsync(devices, cancellationToken, readLighting);
}
