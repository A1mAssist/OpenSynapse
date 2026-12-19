using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerGamepadHapticsState(
    bool? Enabled,
    byte? Intensity,
    byte? Mode);

public sealed partial class RazerGamepadService
{
    public static bool SupportsAudioHaptics(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x0A4C;

    /// <summary>
    /// Wolverine V3 Pro's Sensa HD haptics. A model without the Interhaptics block
    /// simply fails the probe and keeps the page without the card.
    /// </summary>
    public async Task<RazerGamepadHapticsState> ReadHapticsAsync(
        CancellationToken cancellationToken = default)
    {
        var intensity = await TryReadAsync(
            "haptics intensity",
            RazerGamepadProtocol.CreateGetInterhapticsIntensityRequest,
            response =>
            {
                var (enabled, value) = RazerHapticsAccessoryProtocol.ReadIntensity(response);
                return (enabled, (byte)value);
            },
            cancellationToken).ConfigureAwait(false);
        var mode = await TryReadAsync(
            "haptics mode",
            RazerGamepadProtocol.CreateGetInterhapticsModeRequest,
            response => (byte)RazerHapticsAccessoryProtocol.ReadMode(response),
            cancellationToken).ConfigureAwait(false);
        return new RazerGamepadHapticsState(
            intensity.Ok ? intensity.Value.Item1 : null,
            intensity.Ok ? intensity.Value.Item2 : null,
            mode.Ok ? mode.Value : null);
    }

    public Task SetHapticsAsync(
        bool enabled,
        byte intensity,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "haptics intensity",
            (transaction, value) => RazerGamepadProtocol.CreateSetInterhapticsIntensityRequest(
                transaction, value.Item1, value.Item2),
            RazerGamepadProtocol.CreateGetInterhapticsIntensityRequest,
            response =>
            {
                var (actualEnabled, actualIntensity) =
                    RazerHapticsAccessoryProtocol.ReadIntensity(response);
                return (actualEnabled, (byte)actualIntensity);
            },
            (enabled, intensity),
            cancellationToken);
}
