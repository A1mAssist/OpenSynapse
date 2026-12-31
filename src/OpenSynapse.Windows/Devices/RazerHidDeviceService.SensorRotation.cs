using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public async Task<RazerHidSensorRotation> GetSensorRotationAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        var request = RazerProximitySensorProtocol.CreateGetSensorRotationRequest(
            MiddlewareTransactionId);
        var response = await ExecuteAsync(
            connection,
            new RazerHidRequest("razer_proximity_sensor_get_angle_tune", request),
            cancellationToken).ConfigureAwait(false);
        return RazerProximitySensorProtocol.ParseSensorRotation(response, request);
    }

    public Task SetSensorRotationAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        int angle,
        CancellationToken cancellationToken = default)
    {
        var request = RazerProximitySensorProtocol.CreateSetSensorRotationRequest(
            MiddlewareTransactionId, enabled, angle);
        return ExecuteWithoutResultAsync(
            connection,
            new RazerHidRequest("razer_proximity_sensor_set_angle_tune", request),
            cancellationToken);
    }
}
