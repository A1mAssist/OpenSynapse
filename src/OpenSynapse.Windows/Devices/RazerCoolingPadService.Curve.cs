using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    /// <summary>
    /// Smart curves confirm the 0D:01 echo (the accepted 50-RPM target). The
    /// separate 0D:81 value is the fan ramping toward it, which can take several
    /// seconds and is not a write acknowledgement.
    /// </summary>
    public async Task<int> SetCurveSpeedAsync(int rpm, CancellationToken cancellationToken = default)
    {
        var target = RazerCoolingPadProtocol.QuantizeTargetRpm(rpm);
        try
        {
            var response = await QueryAsync(
                RazerCoolingPadProtocol.CreateSetSpeedRequest(target),
                "set curve speed",
                cancellationToken).ConfigureAwait(false);
            var accepted = RazerCoolingPadProtocol.ParseTargetWriteEcho(response, target);
            _diagnostic?.Invoke($"cooling pad set curve speed: accepted {accepted} RPM; 0D:81 ramps toward it");
            return accepted;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException(
                $"Cooling pad curve speed update failed: {exception.Message}", exception);
        }
    }
}
