namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Product 710 device-mode reports. Logo tasks run in Normal mode (0, 0).
/// </summary>
public static class BladeDeviceModeProtocol
{
    public static byte[] CreateSetNormalRequest(byte transactionId = 0x1F) =>
        RazerHidStandardProtocol.SetDeviceMode(transactionId, RazerHidStandardProtocol.NormalDeviceMode, protocol25: false).Report;

    public static byte[] CreateSetSoftwareRequest(byte transactionId = 0x1F) =>
        RazerHidStandardProtocol.SetDeviceMode(transactionId, RazerHidStandardProtocol.DriverDeviceMode, protocol25: false).Report;
}
