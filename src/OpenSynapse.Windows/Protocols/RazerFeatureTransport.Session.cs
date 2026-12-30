using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    internal static bool IsNativeCallPending(string devicePath) => HidEndpointGate.IsNativeCallPending(devicePath);

    internal static void ThrowIfNativeCallPending(string devicePath) => HidEndpointGate.ThrowIfNativeCallPending(devicePath);

    internal static void TrackPendingCall(string devicePath, Task task) => HidEndpointGate.TrackPendingCall(
        devicePath, task, RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath));

    private sealed class RazerFeatureSession(HidFeaturePipeline.Endpoint endpoint) : IRazerFeatureSession
    {
        public byte NextTransactionId() => endpoint.NextTransactionId();

        public Task SendAsync(ReadOnlyMemory<byte> request, CancellationToken cancellationToken) =>
            endpoint.SendAsync(request, cancellationToken);

        public Task SendBatchAsync(IReadOnlyList<byte[]> requests, TimeSpan rowDelay, CancellationToken cancellationToken) =>
            endpoint.SendBatchAsync(requests, rowDelay, cancellationToken);

        public Task<byte[]> QueryAsync(byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, byte responseReportId, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) =>
            endpoint.QueryAsync(RazerFeatureReport.CreateRequest(transactionId, dataSize, commandClass, commandId, arguments.Span),
                deviceWait, responseReportId, cancellationToken, allowRemainingPacketsMismatch);

        public Task<byte[]> QueryPreparedFastAsync(ReadOnlyMemory<byte> request, TimeSpan deviceWait,
            byte responseReportId, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            endpoint.QueryPreparedFastAsync(request, deviceWait, responseReportId, cancellationToken, allowRemainingPacketsMismatch);

        public Task SendBatchFastAsync(IReadOnlyList<byte[]> requests, TimeSpan deviceWait, CancellationToken cancellationToken) =>
            endpoint.SendBatchFastAsync(requests, deviceWait, cancellationToken);

        public ValueTask DisposeAsync() => endpoint.DisposeAsync();
    }
}
