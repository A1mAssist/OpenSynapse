using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App;

internal static partial class OpenSynapseServiceHost
{
    private static OpenSynapseServiceResponse RestartNvidiaPlatformController()
    {
        var result = BladeNvidiaPowerCeilingRecovery.RestartPlatformController();
        return new OpenSynapseServiceResponse(
            OpenSynapseServiceProtocol.Version,
            Handled: true,
            result.Success ? DedicatedGpuSwitchOutcome.Success : DedicatedGpuSwitchOutcome.Failed,
            ExitCode: result.ExitCode,
            Status: null,
            Error: result.Error);
    }
}
