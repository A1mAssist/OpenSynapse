using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    // Missing: not attempted. Zero: restored or no record. Positive: consecutive failures on this connection.
    private readonly Dictionary<string, int> _calibrationAttempts = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxCalibrationRestoreAttempts = 3;

    internal async Task RestoreCalibrationsAsync(IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken, bool periodic = false)
    {
        if (_deviceService is null) return;
        var ready = connections.Where(connection => connection.IsReady &&
            connection.Definition.Category == DeviceCategory.Mouse &&
            RazerProximitySensorProfiles.TryGet(connection.Definition.ProductId, out var profile) &&
            profile.Calibration is not null).ToArray();
        var present = ready.Select(ConnectionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (SelectedDevice is { } selected && (!present.Contains(ConnectionKey(selected.Connection)) ||
            _deviceService.IsCalibrationLinkDown(selected.Connection)))
            await selected.CancelSurfaceCalibrationAsync().ConfigureAwait(true);
        foreach (var stale in _calibrationAttempts.Keys.Where(key => !present.Contains(key)).ToArray())
            _calibrationAttempts.Remove(stale);
        foreach (var connection in ready)
        {
            var key = ConnectionKey(connection);
            var identity = RazerHidDeviceViewModel.CalibrationIdentity(connection);
            if (connection.Definition.ProductId == ViperProduct184Protocol.ProductId)
            {
                // The Viper page saved its calibration under "viper:"; adopt it once.
                RazerSurfaceCalibrationStore.Shared.MigrateLegacyIdentity(identity, "viper:");
            }
            if (RazerSurfaceCalibrationSession.IsActive(connection.InstanceId) ||
                RazerSurfaceCalibrationOperations.IsBusy(identity)) continue;
            var probeWireless = periodic && RazerProximitySensorProfiles.GetConnectionSupport(
                connection.Definition.ProductId, RazerCalibrationConnection.Wireless) == RazerCalibrationSupport.Supported;
            if (!probeWireless && _deviceService.IsCalibrationLinkDown(connection)) continue;
            if (!probeWireless && _calibrationAttempts.TryGetValue(key, out var failures) && (!periodic || failures == 0)) continue;
            try
            {
                if (probeWireless)
                {
                    if (RazerSurfaceCalibrationStore.Shared.Load(identity) is null) continue;
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    probe.CancelAfter(TimeSpan.FromSeconds(2));
                    bool? linked;
                    try { linked = await _deviceService.ReadCalibrationLinkAsync(connection, probe.Token).ConfigureAwait(true); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; }
                    if (SelectedDevice?.Connection.IsSameEndpoint(connection) == true)
                        SelectedDevice.UpdateSurfaceCalibrationAvailability();
                    if (linked == false)
                        continue;
                    key = ConnectionKey(connection);
                }
                if (_calibrationAttempts.GetValueOrDefault(key) >= MaxCalibrationRestoreAttempts) continue;
                var result = await RazerSurfaceCalibrationStore.Shared.RestoreAsync(
                    identity,
                    _deviceService.CreateSurfaceCalibrationClient(connection), cancellationToken).ConfigureAwait(true);
                if (result is not null && (!periodic || result != RazerSurfaceCalibrationReadback.Consistent))
                    _diagnosticLog.TryWrite("surface-calibration", $"{connection.InstanceId} restore={result}");
                if (result is RazerSurfaceCalibrationReadback.Mismatch or RazerSurfaceCalibrationReadback.Unavailable)
                {
                    RememberFailure(key);
                }
                else if (result.HasValue || RazerSurfaceCalibrationStore.Shared.Load(identity) is null)
                {
                    // A busy restore also returns null; leave it eligible for the next pass.
                    _calibrationAttempts[key] = 0;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) { RememberFailure(key); }
            catch (Exception exception)
            {
                RememberFailure(key);
                _diagnosticLog.TryWrite("surface-calibration", $"{connection.InstanceId} restore failed: {exception.Message}");
            }
        }
    }

    private void RememberFailure(string key)
    {
        var failures = _calibrationAttempts.GetValueOrDefault(key);
        if (failures >= MaxCalibrationRestoreAttempts) return;
        _calibrationAttempts[key] = ++failures;
        if (failures == MaxCalibrationRestoreAttempts)
            ReportOperationError(AppStrings.Text("SurfaceCalibrationRestoreFailed"));
    }

    private string ConnectionKey(RazerHidDeviceConnection connection) =>
        $"{connection.Definition.ProductId:X4}:{connection.InstanceId}:{connection.DevicePath}:{_deviceService?.GetCalibrationConnectionGeneration(connection)}";
}
