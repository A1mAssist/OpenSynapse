using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    /// <summary>Smart curves and HyperBoost verify the target after conversion to 50 RPM steps.</summary>
    public async Task<int> SetCurveSpeedAsync(int rpm, CancellationToken cancellationToken = default)
    {
        var target = RazerCoolingPadProtocol.QuantizeTargetRpm(rpm);
        try
        {
            return await WriteAndVerifyTargetAsync(
                RazerCoolingPadProtocol.CreateSetSpeedRequest(target),
                target,
                "set curve speed",
                CurveReadbackAttempts,
                CurveReadbackBudget,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException(
                $"Cooling pad curve speed update failed: {exception.Message}", exception);
        }
    }
}
