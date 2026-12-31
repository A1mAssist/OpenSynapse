using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public RazerKeyboardAudioMuteRuntime? CreateKeyboardAudioMuteRuntime(
        RazerHidDeviceConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.IsReady &&
               RazerKeyboardAudioMuteRuntime.SupportsProductId(connection.Definition.ProductId) &&
               !string.IsNullOrWhiteSpace(connection.DevicePath)
            ? new RazerKeyboardAudioMuteRuntime(
                (muted, token) => SetKeyboardAudioMuteIndicatorAsync(connection, muted, token))
            : null;
    }

    internal async Task SetKeyboardAudioMuteIndicatorAsync(
        RazerHidDeviceConnection connection,
        bool muted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!RazerKeyboardAudioMuteRuntime.SupportsProductId(connection.Definition.ProductId))
            throw new NotSupportedException(
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} has no verified speaker mute LED overlay.");

        RequireReady(connection);
        // 025A main -> 16737 -> 10745 -> 97161.HU -> 85225.io uses temporary LED 24.
        // This overlay releases the existing RGB effect when disabled; it is not Blade 18:04.
        foreach (var request in RazerKeyboardProtocol.MuteOverlay(MiddlewareTransactionId, muted))
            await ExecuteOnceWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
    }
}
