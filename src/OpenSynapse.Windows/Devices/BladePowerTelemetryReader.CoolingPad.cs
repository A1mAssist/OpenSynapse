using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class BladePowerTelemetryReader
{
    /// <summary>
    /// Tells the Blade EC which wired cooling pad is present. Synapse's hyperBoostSystem
    /// sends this 00:58 list on every fan sync; the EC releases the additional HyperBoost
    /// CPU/GPU power budget only after it has the connected pad. Re-sending on each
    /// presence refresh also re-arms the EC after a reboot or sleep, before Synapse has
    /// ever run in that session.
    /// </summary>
    public ValueTask<bool> SetBladeCoolingPadConnectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool connected,
        CancellationToken cancellationToken = default) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladeCoolingPadConnectionCoreAsync(devices, connected, cancellationToken),
            cancellationToken);

    private async ValueTask<bool> SetBladeCoolingPadConnectionCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool connected,
        CancellationToken cancellationToken)
    {
        var blade = _resolver.FindReadyBlade(devices);
        if (blade is null ||
            !BladeModelCapabilities.SupportsHyperBoost(blade.Descriptor.ProductId) ||
            !blade.Owns(CapabilityIds.WiredDeviceStatusSet))
        {
            return false;
        }

        BladeTelemetryReader.EnsureControlWritesAdmitted(blade);
        var arguments = BladeWiredDeviceProtocol.CreateCoolingPadStatusArguments(connected);
        var request = blade.GetCapability(CapabilityIds.WiredDeviceStatusSet)
            .CreateRequest(arguments, BladeWiredDeviceProtocol.DataSize);
        var response = await _client.QueryAsync(
            blade,
            CapabilityIds.WiredDeviceStatusSet,
            arguments,
            cancellationToken,
            BladeWiredDeviceProtocol.DataSize).ConfigureAwait(false);
        BladeWiredDeviceProtocol.ValidateCoolingPadResponse(request, response, connected);
        return true;
    }
}
