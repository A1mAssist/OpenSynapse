using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly SemaphoreSlim _mouseModeSyncGate = new(1, 1);
    private volatile bool _profileMappingTransition;

    internal Task<bool> CaptureMappingProfileAsync(RazerHidDeviceConnection connection,
        string profileName, CancellationToken token) =>
        _deviceService is null ? Task.FromResult(false) : RazerHidMappingProfileSnapshot.CaptureAsync(
            _getProfile(), profileName, connection, _currentPowerSource(),
            new RazerHidMappingTransport(_deviceService, connection), _saveProfileAsync, token);

    internal async Task ApplyProfileMappingTransitionAsync(ProfileDocument previous,
        Func<RazerHidDeviceConnection, string> sourceProfileName,
        Func<Task> changeProfile, Func<Task> saveProfile, CancellationToken token)
    {
        if (_deviceService is null)
        {
            await changeProfile();
            await saveProfile();
            return;
        }
        await _mouseModeSyncGate.WaitAsync(token).ConfigureAwait(true);
        _profileMappingTransition = true;
        await using var mappings = new RazerSoftwareBindingProfileTransition(_deviceService);
        try
        {
            foreach (var device in CurrentConnections)
            {
                var name = sourceProfileName(device);
                if (await CaptureMappingProfileAsync(device, name, token))
                    previous.Profiles[name] = _getProfile().Clone().Profiles[name];
            }
            // Drain outgoing host outputs before changing either the OBM table or its owner.
            await _privateKeyRuntime.SyncAsync([], token, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync);
            if (CurrentConnections.Any(device => device.IsReady && _privateKeyRuntime.IsDriverMode(device.Definition.ProductId)))
                throw new IOException("Could not release the previous mouse mapping mode.");
            await changeProfile();
            await mappings.ApplyAsync(previous.Profiles[previous.ActiveProfileName], _getProfile(),
                CurrentConnections, _currentPowerSource(), token);
            await SyncPrivateKeyDriverModeCoreAsync(token);
            foreach (var device in CurrentConnections.Where(device => device.IsReady && device.Definition.Category == DeviceCategory.Mouse))
                ValidateMouseHostMapping(device.Definition.ProductId);
            await saveProfile();
            mappings.Commit();
        }
        catch (Exception error)
        {
            List<Exception> errors = [error];
            try { await _privateKeyRuntime.SyncAsync([], CancellationToken.None, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync); }
            catch (Exception restoreError) { errors.Add(restoreError); }
            try { await mappings.DisposeAsync(); }
            catch (Exception restoreError) { errors.Add(restoreError); }
            if (errors.Count == 1 && error is OperationCanceledException) throw;
            throw new IOException(string.Join("; ", errors.Select(item => item.Message)),
                errors.Count == 1 ? error : new AggregateException(errors));
        }
        finally
        {
            _profileMappingTransition = false;
            _mouseModeSyncGate.Release();
        }
    }
}
