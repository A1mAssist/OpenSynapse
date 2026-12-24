using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerDeviceTelemetryReader
{
    public ValueTask<bool> SetBladeCoolingPadConnectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool connected,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeCoolingPadConnectionAsync(devices, connected, cancellationToken);
}
