using System.Globalization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal Func<PowerSourceKind, RazerHidLedZone, LightingProfile, CancellationToken, Task<bool>>?
        BrightnessProfileSaver { get; set; }
    internal Func<RazerHidLedZone, byte, CancellationToken, Task<bool>>?
        StudioBrightnessApplier { get; set; }
    private LightingProfile? _lightingEditorBaseline;
    private (bool Enabled, global::Windows.UI.Color Color) _wristRestEditorBaseline;

    private void RememberLightingEditor()
    {
        _lightingEditorBaseline = CreateLightingProfile();
        _wristRestEditorBaseline = (WristRestEnabled, WristRestColor);
    }

    /// <summary>The shared Save button must not replace Studio for a brightness-only edit.</summary>
    internal bool HasOnlyBrightnessChanges
    {
        get
        {
            if (_lightingEditorBaseline is not { } previous ||
                HasWristRestLighting && _wristRestEditorBaseline != (WristRestEnabled, WristRestColor))
                return false;
            var current = CreateLightingProfile();
            return StringComparer.OrdinalIgnoreCase.Equals(previous.Effect, current.Effect) &&
                previous.Parameters.Where(pair => pair.Key != "brightness").All(pair =>
                    current.Parameters.TryGetValue(pair.Key, out var value) && value == pair.Value) &&
                current.Parameters.Keys.All(key => key == "brightness" || previous.Parameters.ContainsKey(key));
        }
    }

    /// <summary>
    /// A zone without a hardware brightness transaction can still dim the
    /// effects whose colours the software chooses.
    /// </summary>
    public bool IsVirtualBrightness => SupportsVirtualBrightness;

    private bool UsesSoftwareBrightness =>
        RazerGlitterLightingProtocol.UsesSoftwareBrightness(Connection.Definition.ProductId);

    private bool SupportsHardwareBrightness =>
        !UsesSoftwareBrightness &&
        SelectedZoneCapabilities?.CanWriteBrightness == true &&
        !_unsupportedBrightnessWrites.Contains(SelectedLightingZone);

    private bool SupportsVirtualBrightness =>
        (UsesSoftwareBrightness ||
         SelectedZoneCapabilities is { CanWriteBrightness: false }) &&
        UsesColor(SelectedLightingEffect);

    private bool SupportsBrightnessWrite =>
        SupportsHardwareBrightness || SupportsVirtualBrightness;

    private byte EffectBrightness => SupportsVirtualBrightness ? Brightness : byte.MaxValue;

    private static bool UsesColor(RazerHidLightingEffect effect) =>
        IsSoftwareLightingEffect(effect) || effect is
            RazerHidLightingEffect.Static or
            RazerHidLightingEffect.Blinking or
            RazerHidLightingEffect.Reactive or
            RazerHidLightingEffect.BreathingSingle or
            RazerHidLightingEffect.BreathingDual or
            RazerHidLightingEffect.StarlightSingle or
            RazerHidLightingEffect.StarlightDual;

    internal void NotifyBrightnessPolicyChanged()
    {
        OnPropertyChanged(nameof(BrightnessVisibility));
        OnPropertyChanged(nameof(BrightnessWriteVisibility));
        OnPropertyChanged(nameof(BrightnessEditorVisibility));
        OnPropertyChanged(nameof(CanWriteBrightness));
        OnPropertyChanged(nameof(CanEditBrightness));
        OnPropertyChanged(nameof(BrightnessText));
        OnPropertyChanged(nameof(IsVirtualBrightness));
    }

    public Task ApplyBrightnessAsync(CancellationToken cancellationToken = default)
    {
        var zone = SelectedLightingZone;
        var capabilities = SelectedZoneCapabilities;
        var hardware = SupportsHardwareBrightness;
        var virtualBrightness = SupportsVirtualBrightness;
        var brightness = Brightness;
        var power = SelectedLightingPowerState;
        var activeProfile = _getActiveProfile?.Invoke();
        var profile = CreateLightingProfile();
        return RunZoneWriteAsync(() => hardware || virtualBrightness,
            () => IsBrightnessBusy, value => IsBrightnessBusy = value,
            async () =>
            {
                // Persist just this field before touching hardware. A failed/cancelled
                // save leaves both Studio and the device unchanged. The saver captures
                // the profile synchronously, before its first await.
                var persisted = BrightnessProfileSaver is { } save
                    ? await save(power, zone, profile, cancellationToken)
                    : _lightingProfileSaver is not { } fallback ||
                        await fallback(power, zone, profile, cancellationToken);
                if (!persisted)
                    throw new RazerHidProfileSaveException("RazerHid lighting brightness could not be saved.");
                var stillActive = activeProfile is null || ReferenceEquals(activeProfile, _getActiveProfile?.Invoke());
                var sameEditor = stillActive && SelectedLightingZone == zone &&
                    SelectedLightingPowerState == power;
                if (sameEditor)
                {
                    if (_lightingEditorBaseline is { } baseline)
                        baseline.Parameters["brightness"] = brightness.ToString(CultureInfo.InvariantCulture);
                    else
                        RememberLightingEditor();
                }
                if (stillActive && power == (_powerStateProvider?.Invoke() ?? PowerSourceKind.Unknown) &&
                    !LightingHardwareControlPolicy.IsDisabled)
                {
                    var studioApplied = StudioBrightnessApplier is { } apply &&
                        await apply(zone, brightness, cancellationToken);
                    if (!studioApplied && hardware)
                        await _service.SetBrightnessAsync(Connection, brightness,
                            Connection.Definition.DefaultStorage, zone, cancellationToken);
                    else if (!studioApplied && virtualBrightness)
                        await ApplyBrightnessEffectAsync(zone, cancellationToken);
                    if (hardware && capabilities!.CanReadBrightness)
                    {
                        try
                        {
                            var actual = await _service.GetBrightnessAsync(Connection,
                                Connection.Definition.DefaultStorage, zone, cancellationToken);
                            if (SelectedLightingZone == zone && SelectedLightingPowerState == power && Brightness == brightness)
                                Brightness = actual;
                        }
                        catch (NotSupportedException)
                        {
                            _unsupportedBrightnessReads.Add(zone);
                            OnLightingSelectionChanged();
                        }
                    }
                }
                if (sameEditor) _brightnessKnown = true;
                OnPropertyChanged(nameof(BrightnessText));
            }, cancellationToken,
            () =>
            {
                _unsupportedBrightnessWrites.Add(zone);
                OnLightingSelectionChanged();
            });
    }
}
