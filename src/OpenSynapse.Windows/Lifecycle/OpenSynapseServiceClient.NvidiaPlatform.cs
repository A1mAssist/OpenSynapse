namespace OpenSynapse.Windows.Lifecycle;

public static partial class OpenSynapseServiceClient
{
    /// <summary>
    /// Asks the machine service to restart nvpcf so it re-reads the HyperBoost GPU
    /// power ceiling. Null means the service is unavailable or predates this operation,
    /// so the caller may use the elevated helper fallback. The operation is a pnpWrite:
    /// a dispatched request is never retried and an uncertain response does not fall
    /// back to UAC.
    /// </summary>
    internal static async Task<bool?> TryRestartNvidiaPlatformControllerAsync(
        TimeSpan? responseTimeout = null,
        CancellationToken cancellationToken = default)
    {
        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.RestartNvidiaPlatformControllerOperation,
            Enabled: null);

        var response = await SendForResponseAsync(request, cancellationToken, responseTimeout).ConfigureAwait(false);
        return response is { Handled: true }
            ? response.Outcome == DedicatedGpuSwitchOutcome.Success
            : null;
    }
}
