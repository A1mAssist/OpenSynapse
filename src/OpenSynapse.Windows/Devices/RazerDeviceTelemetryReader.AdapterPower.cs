using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerDeviceTelemetryReader
{
    public ValueTask<BladeAdapterPowerSnapshot?> ReadBladeAdapterPowerAsync(
        IReadOnlyList<DeviceDescriptor> devices, CancellationToken cancellationToken = default) =>
        _bladeReader.ReadAdapterPowerAsync(devices, cancellationToken);
}

internal sealed partial class BladeTelemetryReader
{
    // An explicit check is independent of background probe suppression and never admits writes.
    internal async ValueTask<BladeAdapterPowerSnapshot?> ReadAdapterPowerAsync(
        IReadOnlyList<DeviceDescriptor> devices, CancellationToken token)
    {
        var blade = _resolver.FindReadyBlade(devices);
        return blade is not null && blade.Owns(CapabilityIds.AdapterPowerGet)
            ? await BladePowerTelemetryShared.ReadAdapterPowerAsync(_client, blade, token)
            : null;
    }
}
