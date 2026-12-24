using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class BladeTelemetryReader
{
    public ValueTask<bool> SetBladeCoolingPadConnectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool connected,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeCoolingPadConnectionAsync(devices, connected, cancellationToken);
}
