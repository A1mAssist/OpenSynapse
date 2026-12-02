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
            ? new RazerKeyboardAudioMuteRuntime(_transport, connection.DevicePath)
            : null;
    }
}
