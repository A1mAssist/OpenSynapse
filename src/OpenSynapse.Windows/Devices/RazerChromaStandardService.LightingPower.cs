using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerChromaStandardService
{
    /// <summary>Captures only brightness for a reversible power-policy override.</summary>
    public async Task<byte> GetBrightnessAsync(CancellationToken cancellationToken = default) => _channel switch
    {
        RazerChromaChannel.Standard => RazerChromaStandardProtocol.ReadBrightnessPercent(
            await QueryAsync(RazerChromaStandardProtocol.GetBrightness, "read brightness", cancellationToken).ConfigureAwait(false)),
        RazerChromaChannel.LegacyBrightness => await ReadLegacyBrightnessAsync(cancellationToken).ConfigureAwait(false),
        RazerChromaChannel.LegacyPerLed or RazerChromaChannel.LedMatrix =>
            await ReadLegacyPerLedBrightnessAsync(cancellationToken).ConfigureAwait(false),
        _ => throw new NotSupportedException("This lighting channel has no brightness control."),
    };
}
