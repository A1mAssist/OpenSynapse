using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal async Task<bool> RestoreConfiguredLightingAfterExternalAsync(CancellationToken cancellationToken)
    {
        if (_lightingProfileResolver is null || !IsReady || RequiresRescan) return false;
        if (!LightingEnabled) return await DisableLightingAsync(cancellationToken);

        // The editor may be showing another power profile; restore the active one.
        var profile = _lightingProfileResolver(
            _powerStateProvider?.Invoke() ?? PowerSourceKind.Unknown, SelectedLightingZone);
        if (profile is null) return false;
        var ledOff = profile.Parameters.TryGetValue("enabled", out var rawEnabled) &&
            bool.TryParse(rawEnabled, out var enabled) && !enabled;
        var dark = TryGetByte(profile, "brightness", out var brightness) && brightness == 0;
        if (ledOff || (dark && (!SupportsHardwareBrightness || string.IsNullOrWhiteSpace(profile.Effect))))
            return await DisableLightingAsync(cancellationToken);

        var dockAutomated = IsMouseDock && _mouseDockLighting is not null &&
            RazerMouseDockLightingController.IsAutomatedProfile(profile);
        var software = false;
        var effect = default(RazerHidLightingEffect);
        if (!dockAutomated)
        {
            if (!Enum.TryParse(profile.Effect, true, out effect))
                return false;
            software = IsSoftwareLightingEffect(effect);
            if (!software && (!Has(RazerHidBackendCapability.LightingEffectWrite) ||
                    Connection.LightingZones.GetValueOrDefault(SelectedLightingZone)?.LightingEffects.Contains(effect) != true ||
                    _unsupportedLighting.Contains((SelectedLightingZone, effect))))
                return false;
        }

        ApplyLightingProfileToEditor(profile);
        var editorPower = _lightingPowerProfileIndex;
        try
        {
            _lightingPowerProfileIndex = 0;
            await ApplyLightingProfileToHardwareAsync(profile, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _lightingPowerProfileIndex = editorPower;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (dockAutomated || (software ? HasRunningSoftwareLighting && _operationSucceeded :
                !_unsupportedLighting.Contains((SelectedLightingZone, effect)))) &&
            (!TryGetByte(profile, "brightness", out _) || !_unsupportedBrightnessWrites.Contains(SelectedLightingZone)) &&
            (!profile.Parameters.ContainsKey("enabled") || !_unsupportedLedStateWrites.Contains(SelectedLightingZone));
    }
}
