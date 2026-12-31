using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Sends HID feature reports through the RZCONTROL endpoint that Razer's
/// per-device filter driver exposes. Windows HID cannot carry the 320-byte
/// ARGB frame itself, but the driver forwards any length to SET_FEATURE.
/// </summary>
internal static class RazerFilterControlTransport
{
    private static readonly HidOutputTransport Output = new(RazerPeripheralFirmwareMaintenance.EnterEndpointOperation,
        static (path, method, query) => method == HidOutputMethod.Feature && !query
            ? new HidControlWriter(path, RazerFilterInputProtocol.SetFeature)
            : throw new NotSupportedException("Only SET_FEATURE is allowed on this endpoint."));

    internal static ValueTask SetFeatureAsync(string controlDevicePath, byte[] report, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlDevicePath);
        ArgumentNullException.ThrowIfNull(report);
        return new(Output.SendFeatureAsync(controlDevicePath, report.ToArray(), cancellationToken));
    }

    internal static byte[] Transfer(string controlDevicePath, byte[] input, int outputLength, uint controlCode)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(controlDevicePath);
        return HidFeatureIo.ExchangeControl(controlDevicePath, controlCode, input, outputLength, readWrite: false);
    }
}
