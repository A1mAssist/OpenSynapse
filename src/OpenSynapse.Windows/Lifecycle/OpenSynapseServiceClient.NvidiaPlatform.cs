namespace OpenSynapse.Windows.Lifecycle;

public static partial class OpenSynapseServiceClient
{
    /// <summary>
    /// Asks the machine service to restart nvpcf so it re-reads the HyperBoost GPU
    /// power ceiling. Null means the service is unavailable or predates this operation,
    /// so the caller may use the elevated helper fallback.
    /// </summary>
    internal static async Task<bool?> TryRestartNvidiaPlatformControllerAsync(
        CancellationToken cancellationToken = default)
    {
        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.RestartNvidiaPlatformControllerOperation,
            Enabled: null);

        var response = await SendForResponseAsync(request, cancellationToken).ConfigureAwait(false);
        return response is { Handled: true }
            ? response.Outcome == DedicatedGpuSwitchOutcome.Success
            : null;
    }
}
