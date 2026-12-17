using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace
{
    private readonly MouseLightingPowerRuntime _mouseLightingPower = new();
    private IReadOnlyDictionary<string, string> _mouseLightingOutputOwners =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    internal bool IsMouseLightingSuspended(string outputId) =>
        _mouseLightingPower.IsSuspended(outputId) ||
        Volatile.Read(ref _mouseLightingOutputOwners).TryGetValue(outputId, out var owner) &&
        _mouseLightingPower.IsSuspended(owner);

    private static bool HasMouseLightingPower(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Mouse &&
        !RazerGlitterLightingProtocol.UsesSoftwareBrightness(connection.Definition.ProductId) &&
        connection.LightingZones.Values.Any(zone => zone.CanReadBrightness && zone.CanWriteBrightness);

    private static bool HasMouseLightingPower(RazerChromaDeviceConnection connection) =>
        connection.Category == DeviceCategory.Mouse && connection.Channel is not (RazerChromaChannel.None or RazerChromaChannel.Legacy);

    internal Task RestoreMouseLightingPowerAsync(CancellationToken cancellationToken = default) =>
        EvaluateMouseLightingPowerAsync(cancellationToken, restore: true);

    private async Task EvaluateMouseLightingPowerAsync(CancellationToken cancellationToken, bool restore = false)
    {
        if (LightingHardwareControlPolicy.IsDisabled) return;
        await _deviceOperationGate.WaitAsync(cancellationToken);
        try { await EvaluateMouseLightingPowerCoreAsync(cancellationToken, restore); }
        finally { _deviceOperationGate.Release(); }
    }

    private async Task EvaluateMouseLightingPowerCoreAsync(CancellationToken cancellationToken, bool restore)
    {
        var targets = new List<MouseLightingPowerTarget>();
        var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var connections = _razerHid.CurrentConnections;
        if (_razerHid.DeviceService is { } service)
        {
            foreach (var connection in connections.Where(connection => connection.IsReady && HasMouseLightingPower(connection)))
            {
                outputOwners[connection.InstanceId] = connection.InstanceId;
                var policy = ResolveMouseLightingPower(connection.ToDescriptor());
                foreach (var (zone, capabilities) in connection.LightingZones)
                {
                    if (!capabilities.CanReadBrightness || !capabilities.CanWriteBrightness) continue;
                    targets.Add(new MouseLightingPowerTarget(
                        $"{connection.InstanceId}#brightness-{(byte)zone:X2}", connection.InstanceId, policy,
                        token => service.GetBrightnessAsync(connection, RazerHidStorage.Temporary, zone, token),
                        (brightness, token) => service.SetBrightnessAsync(connection, brightness, RazerHidStorage.Temporary, zone, token)));
                }
            }
        }
        if (_accessories is not null)
        {
            foreach (var row in _accessories.ChromaDevices.Where(row => HasMouseLightingPower(row.Connection)))
            {
                var connection = row.Connection;
                var twin = connections.FirstOrDefault(connection.IsForDevice);
                // One physical mouse can appear on both output transports. Capture
                // its brightness once; a second snapshot would capture our own zero.
                if (twin is not null && outputOwners.TryGetValue(twin.InstanceId, out var owner))
                {
                    outputOwners[connection.OutputId] = owner;
                    continue;
                }
                outputOwners[connection.OutputId] = connection.OutputId;
                if (twin is not null) outputOwners[twin.InstanceId] = connection.OutputId;
                var descriptor = twin?.ToDescriptor() ?? new DeviceDescriptor(
                    connection.InstanceId ?? connection.OutputId, connection.Name, 0x1532, connection.ProductId,
                    DeviceAccessState.Available, DeviceCapabilityState.PendingValidation, 91, 1, 2, "chroma", DeviceCategory.Mouse);
                var policy = ResolveMouseLightingPower(descriptor);
                var chroma = new RazerChromaStandardService(new RazerFeatureTransport(), connection.DevicePath,
                    TimeSpan.FromMilliseconds(20), null, connection.Channel, connection.ProductId);
                targets.Add(new MouseLightingPowerTarget(connection.OutputId, connection.OutputId, policy,
                    chroma.GetBrightnessAsync, (brightness, token) => chroma.SetBrightnessAsync(brightness, token)));
            }
        }
        Volatile.Write(ref _mouseLightingOutputOwners, outputOwners);
        _razerHid.SelectedDevice?.RefreshLightingPowerProfile();
        var idle = PhysicalInputTracker.IsTracking
            ? PhysicalInputTracker.IdleFor : TimeSpan.FromMilliseconds(ReadSystemIdleMilliseconds());
        if (await _mouseLightingPower.UpdateAsync(targets, restore || IsDisplayAvailable, restore ? TimeSpan.Zero : idle,
                (id, error) => _diagnosticLog.TryWrite("mouse-lighting-power", $"{id}: {error.Message}"), cancellationToken))
            Interlocked.Exchange(ref _peripheralWakeRequested, 1);
    }

    private MouseLightingPowerProfile ResolveMouseLightingPower(DeviceDescriptor descriptor)
    {
        var profileName = GetDeviceProfileName(new DeviceBindingKey(descriptor.VendorId, descriptor.ProductId, descriptor.InstanceId ?? descriptor.Id));
        return ProfileResolver.Resolve(Profile, descriptor, _currentPowerSource(), profileName).Viper.LightingPower
            ?? new MouseLightingPowerProfile();
    }
}
