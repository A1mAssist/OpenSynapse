using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Lifecycle;

public static partial class OpenSynapseServiceClient
{
    internal sealed class XtuServiceException(string? error) : InvalidOperationException(
        error ?? "OpenSynapseService is missing, outdated or unavailable.")
    {
        internal bool NeedsService { get; } = error is null;
    }

    internal static async Task<CpuPowerLimitReport> SendIntelXtuAsync(IntelXtuRequest request, CancellationToken token)
    {
        var response = await SendForResponseAsync(new(OpenSynapseServiceProtocol.Version,
            request.Restore ? OpenSynapseServiceProtocol.IntelXtuRestoreOperation : request.Pl1 is not null
                ? OpenSynapseServiceProtocol.IntelXtuWriteOperation : OpenSynapseServiceProtocol.IntelXtuReadOperation,
            Enabled: null, ProductId: request.ProductId, Pl1Watts: (double?)request.Pl1,
            Pl2Watts: (double?)request.Pl2, XtuSettings: request.Pl1.HasValue ? request.Settings : null),
            token, TimeSpan.FromSeconds(request.Pl1.HasValue ? 40 : 15)).ConfigureAwait(false);
        if (response is null) throw new XtuServiceException(null);
        if (response.Outcome != DedicatedGpuSwitchOutcome.Success || response.PowerLimit is not
            { Availability: CpuPowerLimitAvailability.Available, Backend: CpuPowerLimitBackend.RazerIntelXtu,
              Xtu: { Pl1: >= 8 and <= 250, Pl2: >= 8 and <= 250 } } report || report.BladeProductId != request.ProductId)
            throw new XtuServiceException(response.Error ?? "Invalid XTU service response.");
        return report with { XtuViaService = true };
    }
}
