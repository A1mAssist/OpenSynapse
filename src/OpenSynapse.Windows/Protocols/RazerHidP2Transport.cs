using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

// Read-only probe, separate from the legacy mouse owner's read/write IOCTL pair.
// Reject writes before opening a driver handle and match the exact snapshot sent.
internal static class RazerHidP2Transport
{
    internal const uint TransferControlCode = 0x88883024;

    internal static ValueTask<byte[]> ReadAsync(
        string devicePath,
        byte[] packet,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentNullException.ThrowIfNull(packet);
        var snapshot = packet.ToArray();
        var requestFrame = RazerHidP2Protocol.CreateTransportFrame(snapshot);
        return new(Task.Run(() =>
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
            var response = HidFeatureIo.ExchangeControl(devicePath, TransferControlCode, requestFrame, requestFrame.Length,
                readWrite: false, cancellationToken);
            return RazerHidP2Protocol.ParseTransportFrame(response, snapshot);
        }, cancellationToken));
    }
}
