using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private static readonly RazerHidLightingEffect[] SoftwareLightingEffects =
    [
        RazerHidLightingEffect.SoftwareAudioMeter,
        RazerHidLightingEffect.SoftwareSpectrum,
        RazerHidLightingEffect.SoftwareWave,
        RazerHidLightingEffect.SoftwareFire,
        RazerHidLightingEffect.SoftwareWheel,
        RazerHidLightingEffect.SoftwareGradient,
        RazerHidLightingEffect.SoftwareRipple,
        RazerHidLightingEffect.SoftwareTidal,
        RazerHidLightingEffect.SoftwareRadiate,
        RazerHidLightingEffect.SoftwareChromaFile,
    ];

}
