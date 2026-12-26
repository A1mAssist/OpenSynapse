using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    internal async Task RestoreLightingAfterExternalAsync(
        PowerSourceKind powerSource, CancellationToken cancellationToken)
    {
        var document = CurrentKeyboardProfile() ??
            throw new InvalidOperationException("The keyboard lighting profile is unavailable.");
        if (IsExcludedFrom(document)) return;
        var settings = ProfileResolver.ResolveWithDeviceKey(
            document, CreateProfileDescriptor(), powerSource, ProfileDeviceKey).Chroma;
        // Legacy keyboards have no brightness command; a saved zero must still stay dark.
        if (_connection.UsesLegacyChroma && settings.BrightnessPercent is 0)
        {
            await OpenChromaService().SetEffectAsync(RazerChromaEffect.Off, [], cancellationToken);
            return;
        }
        RazerChromaEffect effect;
        byte[] colors;
        if (string.IsNullOrWhiteSpace(settings.Effect))
        {
            // The Studio-only HID endpoint cannot capture a baseline. Prefer the keyboard card's last known effect, including Off.
            effect = _hasAppliedEffect ? Effects[_appliedEffectIndex] : RazerChromaEffect.Spectrum;
            colors = EffectColors(effect, _appliedPrimaryColor, _appliedSecondaryColor);
        }
        else if (!Enum.TryParse(settings.Effect, true, out effect) || !Effects.Contains(effect) ||
                 !TryBuildColors(effect, settings, out colors))
            throw new InvalidOperationException("The saved keyboard lighting effect is invalid or unsupported.");

        var service = OpenChromaService();
        // Studio overwrote the hardware, so the card's last-applied cache cannot skip this write.
        if (!_connection.UsesLegacyChroma && settings.BrightnessPercent is int brightness)
            await service.SetBrightnessAsync((byte)Math.Clamp(brightness, 0, 100), cancellationToken);
        await service.SetEffectAsync(effect, colors, cancellationToken);
    }
}
