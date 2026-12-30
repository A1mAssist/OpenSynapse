using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerRipsawTransport(string devicePath)
{
    internal Task<byte[]> QueryAsync(byte[] request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        RazerRipsawProtocol.ValidateResponse(request);
        return CancellableNativeCall.RunAsync(() =>
        {
            using var handle = HidFeatureIo.OpenReadWrite(devicePath, "Could not open Ripsaw HD.");
            HidFeatureIo.Write(handle, request, "Ripsaw HD feature write failed.");
            cancellationToken.ThrowIfCancellationRequested();
            return HidFeatureIo.Read(handle, RazerRipsawProtocol.ReportLength, RazerRipsawProtocol.ReportId,
                "Ripsaw HD feature read failed.");
        }, RazerRipsawProtocol.Timeout, cancellationToken);
    }
}
