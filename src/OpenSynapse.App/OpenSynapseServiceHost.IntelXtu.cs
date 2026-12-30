using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App;

internal static partial class OpenSynapseServiceHost
{
    private static async Task<OpenSynapseServiceResponse> ExecuteIntelXtuAsync(OpenSynapseServiceRequest request)
    {
        try
        {
            var report = await RazerIntelXtu.RunAsync(new IntelXtuRequest
            {
                ProductId = (ushort)request.ProductId!.Value,
                Pl1 = (decimal?)request.Pl1Watts, Pl2 = (decimal?)request.Pl2Watts,
                Settings = request.XtuSettings ?? default,
                Restore = request.Operation == OpenSynapseServiceProtocol.IntelXtuRestoreOperation,
            }, CancellationToken.None, viaService: true).ConfigureAwait(false);
            return new(request.Version, true, DedicatedGpuSwitchOutcome.Success, 0, null, null, PowerLimit: report);
        }
        catch (Exception error) when (RazerIntelXtu.IsComponentFailure(error) || error is TimeoutException)
        {
            return new(request.Version, true, DedicatedGpuSwitchOutcome.Failed, 1, null, error.Message);
        }
    }
}
