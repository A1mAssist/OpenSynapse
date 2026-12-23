using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// Profile replay intentionally skips excluded devices. Restore their explicit manual choices only on USB arrival.
internal sealed class LeviathanV2XReconnect
{
    private readonly List<RazerHidDeviceConnection> _connected = [];

    internal async Task<bool> RestoreAsync(
        RazerHidDeviceService service, IReadOnlyList<RazerHidDeviceConnection> connections,
        MachineSettings machine, Func<RazerHidDeviceConnection, bool> isExcluded,
        CancellationToken cancellationToken)
    {
        var ready = connections.Where(connection => connection.Definition.ProductId == LeviathanV2XProtocol.ProductId &&
            connection.IsReady && !string.IsNullOrWhiteSpace(connection.DevicePath) &&
            !RazerPeripheralFirmwareMaintenance.IsMaintained(connection.Definition.ProductId, connection.InstanceId)).ToArray();
        _connected.RemoveAll(previous => !ready.Any(previous.IsSameEndpoint));
        var success = true;
        foreach (var connection in ready)
        {
            if (_connected.Any(connection.IsSameEndpoint)) continue;
            var descriptor = connection.ToDescriptor();
            if (machine.LeviathanV2XAudio.TryGetValue(ProfileResolver.GetDeviceKey(descriptor), out var saved) &&
                isExcluded(connection) && service.CreateLeviathanV2XAudio(connection) is { } audio)
            {
                try
                {
                    var result = await service.RunExclusiveAsync(connection, token =>
                        LeviathanV2XAudioProfileApplier.ApplySettingsAsync(audio, descriptor.Id, saved,
                            defaultSleepOff: false, token), cancellationToken).ConfigureAwait(true);
                    if (result.Status == ProfileDeviceApplyStatus.Failed)
                    {
                        success = false;
                        continue;
                    }
                }
                catch (Exception exception) when (LeviathanV2XAudioService.IsExpectedException(exception))
                {
                    audio.Log($"reconnect failed: {exception.Message}");
                    success = false;
                    continue;
                }
            }
            _connected.Add(connection);
        }
        return success;
    }
}
