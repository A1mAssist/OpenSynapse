namespace OpenSynapse.Core.Devices;

public partial interface IRazerDeviceTelemetryReader
{
    ValueTask<BladeAdapterPowerSnapshot?> ReadBladeAdapterPowerAsync(
        IReadOnlyList<DeviceDescriptor> devices, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<BladeAdapterPowerSnapshot?>(null);
}
