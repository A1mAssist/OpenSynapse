namespace OpenSynapse.Windows.Protocols;

internal static class RazerFeatureResponseDiagnostics
{
    internal static string DescribeResponsePrefix(ReadOnlySpan<byte> response) =>
        RazerFeatureTransport.Pipeline.DescribeResponsePrefix(response);

    internal static string DescribeCapabilityProbeFailure(
        ushort productId,
        string capability,
        byte[] request,
        byte[]? response,
        Exception? error) =>
        RazerFeatureTransport.Pipeline.DescribeCapabilityProbeFailure(productId, capability, request, response, error);
}
