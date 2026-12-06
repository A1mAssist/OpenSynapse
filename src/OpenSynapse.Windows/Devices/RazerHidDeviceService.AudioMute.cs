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
        const byte storage = 0x00;
        const byte volumeLed = 0x18;
        if (muted)
        {
            await ExecuteOnceWithoutResultAsync(connection, new RazerHidRequest(
                "keyboard_mute_led_rgb", RazerFeatureReport.CreateRequest(
                    MiddlewareTransactionId, 0x05, 0x03, 0x01, [storage, volumeLed, 255, 0, 0])),
                cancellationToken).ConfigureAwait(false);
            await ExecuteOnceWithoutResultAsync(connection, new RazerHidRequest(
                "keyboard_mute_led_effect", RazerFeatureReport.CreateRequest(
                    MiddlewareTransactionId, 0x03, 0x03, 0x02, [storage, volumeLed, 0])),
                cancellationToken).ConfigureAwait(false);
        }
        await ExecuteOnceWithoutResultAsync(connection, new RazerHidRequest(
            "keyboard_mute_led_state", RazerFeatureReport.CreateRequest(
                MiddlewareTransactionId, 0x03, 0x03, 0x00, [storage, volumeLed, muted ? (byte)1 : (byte)0])),
            cancellationToken).ConfigureAwait(false);
    }
}
