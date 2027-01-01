using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private Task StopSoftwareLightingAsync(CancellationToken cancellationToken, bool restore = true) =>
        _lightingSession.StopAsync(cancellationToken, restore);

    internal Task StopLightingRuntimeAsync(CancellationToken cancellationToken = default, bool restore = true) =>
        _lightingSession.StopAsync(cancellationToken, restore);

    internal void RearmSoftwareLighting() => _lightingSession.Rearm();
}
