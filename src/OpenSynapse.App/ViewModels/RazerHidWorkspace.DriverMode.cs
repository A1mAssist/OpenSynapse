using System.Collections.Concurrent;
using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    // A device whose mode was already repaired must not be rewritten on every device-tree
    // change; three HID round trips at the 31 ms device wait is not free.
    private readonly ConcurrentDictionary<string, byte> _driverModeChecked =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Re-asserts driver mode on the readout heartbeat. SyncAsync throttles the
    /// actual device read to once per 30 seconds.
    /// </summary>
    internal Task KeepAliveDriverModeAsync(CancellationToken cancellationToken) =>
        SyncPrivateKeyDriverModeAsync(cancellationToken);

    private readonly Dictionary<string, RazerMouseHostMappingSession> _mouseHostSessions =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A mouse only needs host mapping while it is actually in driver mode. The
    /// session is device-scoped, so a second mouse is never touched.
    /// </summary>
    private async Task SyncMouseHostMappingAsync(CancellationToken cancellationToken)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in CurrentConnections)
        {
            if (!connection.IsReady ||
                connection.Definition.Category != DeviceCategory.Mouse ||
                !_privateKeyRuntime.IsDriverMode(connection.Definition.ProductId) ||
                !RazerMouseHostMappingSession.IsEnabled(connection.Definition.ProductId) ||
                string.IsNullOrWhiteSpace(connection.DevicePath))
            {
                continue;
            }

            wanted.Add(connection.InstanceId);
            if (_mouseHostSessions.ContainsKey(connection.InstanceId))
            {
                continue;
            }

            var mappings = ProfileResolver
                .Resolve(_getProfile(), connection.ToDescriptor(), _currentPowerSource())
                .Viper.ButtonMappings ?? [];
            var session = await RazerMouseHostMappingSession.StartAsync(
                connection.DevicePath!,
                connection.Definition.ProductId,
                connection.InstanceId,
                mappings,
                (input, isDown, layer) => _deviceService?.RaiseHostMappingInput(input, isDown, layer),
                message => _diagnosticLog.TryWrite("mouse-host-mapping", message),
                cancellationToken).ConfigureAwait(true);
            if (session is not null)
            {
                _mouseHostSessions[connection.InstanceId] = session;
            }
        }

        foreach (var instanceId in _mouseHostSessions.Keys.Where(id => !wanted.Contains(id)).ToArray())
        {
            if (!_mouseHostSessions.Remove(instanceId, out var session)) continue;
            try
            {
                await session.DisposeAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("mouse-host-mapping", $"stop failed: {exception.Message}");
            }
        }
    }

    private void PruneDriverModeChecked(IReadOnlyList<RazerHidDeviceConnection> connections)
    {
        var presentInstances = connections
            .Select(static connection => connection.InstanceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var instanceId in _driverModeChecked.Keys)
        {
            if (!presentInstances.Contains(instanceId))
            {
                _driverModeChecked.TryRemove(instanceId, out _);
            }
        }
    }
}
