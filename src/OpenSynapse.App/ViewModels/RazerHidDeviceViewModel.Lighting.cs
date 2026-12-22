using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan SoftwareLightingFrameInterval =
        TimeSpan.FromMilliseconds(1000d / 60d);

    public async Task LoadLightingAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            await ApplyConfiguredLightingAsync(cancellationToken).ConfigureAwait(true);
            return;
        }
        if (!IsReady || RequiresRescan || _wirelessIdle || IsLightingLoading || SelectedZoneCapabilities is null)
        {
            return;
        }
        var selectedZone = SelectedLightingZone;
        IsLightingLoading = true;
        try
        {
            var zone = SelectedZoneCapabilities;
            if (!UsesSoftwareBrightness && zone.CanReadBrightness &&
                !_unsupportedBrightnessReads.Contains(selectedZone))
                await ReadZoneAsync(selectedZone, _unsupportedBrightnessReads, async () =>
                {
                    var brightness = await _service.GetBrightnessAsync(Connection,
                        Connection.Definition.DefaultStorage, selectedZone, cancellationToken);
                    if (SelectedLightingZone != selectedZone) return;
                    Brightness = brightness;
                    _brightnessKnown = true;
                    OnPropertyChanged(nameof(BrightnessText));
                });
            if (SelectedLightingZone == selectedZone && zone.CanReadState &&
                !_unsupportedLedStateReads.Contains(selectedZone))
                await ReadZoneAsync(selectedZone, _unsupportedLedStateReads, async () =>
                {
                    var enabled = await _service.GetLedStateAsync(Connection,
                        Connection.Definition.DefaultStorage, selectedZone, cancellationToken);
                    if (SelectedLightingZone != selectedZone) return;
                    LedEnabled = enabled;
                    _ledStateKnown = true;
                    OnPropertyChanged(nameof(LedStateText));
                });
            // Glitter stores the software-dimmed colour in hardware, so reading it back
            // would replace the base colour with an already scaled value.
            if (SelectedLightingZone == selectedZone && !UsesSoftwareBrightness && zone.CanReadColor &&
                !_unsupportedLedColorReads.Contains(selectedZone))
                await ReadZoneAsync(selectedZone, _unsupportedLedColorReads, async () =>
                {
                    var color = await _service.GetLedColorAsync(Connection,
                        Connection.Definition.DefaultStorage, selectedZone, cancellationToken);
                    if (SelectedLightingZone != selectedZone) return;
                    PrimaryColor = ToColor(color);
                });
            // The soundbar answers its own Chroma effect read even though it publishes no
            // RazerHid classic selector, so it opts in here rather than through a capability.
            if (SelectedLightingZone == selectedZone &&
                (zone.CanReadEffect || Connection.Definition.ProductId == LeviathanV2XProtocol.ProductId) &&
                !_unsupportedLedEffectReads.Contains(selectedZone))
                await ReadZoneAsync(selectedZone, _unsupportedLedEffectReads, async () =>
                {
                    var effect = await _service.GetLedEffectAsync(Connection,
                        Connection.Definition.DefaultStorage, selectedZone, cancellationToken);
                    if (SelectedLightingZone != selectedZone) return;
                    if (effect is { } value && LightingEffects.Contains(value)) SelectedLightingEffect = value;
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
        }
        finally
        {
            IsLightingLoading = false;
        }
        if (SelectedLightingZone != selectedZone && !cancellationToken.IsCancellationRequested)
            await LoadLightingAsync(cancellationToken);
        else if (SelectedLightingZone == selectedZone && !cancellationToken.IsCancellationRequested)
            RememberLightingEditor();
    }

    /// <summary>
    /// Returns false when the hardware write failed, so a boot-time restore can
    /// retry a device whose firmware was still busy instead of assuming success.
    /// </summary>
    public async Task<bool> ApplyConfiguredLightingAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            if (_lightingProfileResolver is not null && IsReady && !RequiresRescan)
            {
                var saved = _lightingProfileResolver(SelectedLightingPowerState, SelectedLightingZone);
                if (saved is not null)
                {
                    ApplyLightingProfileToEditor(saved);
                }
            }
            return true;
        }
        if (_lightingProfileResolver is null || !IsReady || RequiresRescan)
        {
            return true;
        }

        if (!LightingEnabled)
        {
            await DisableLightingAsync(cancellationToken);
            return true;
        }

        var profile = _lightingProfileResolver(SelectedLightingPowerState, SelectedLightingZone);
        if (profile is null)
        {
            return true;
        }

        ApplyLightingProfileToEditor(profile);
        if (!IsSelectedLightingPowerActive)
        {
            return true;
        }

        try
        {
            await ApplyLightingProfileToHardwareAsync(profile, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
            return false;
        }
    }

    public async Task ApplyLightingSettingsAsync(
        CancellationToken cancellationToken = default, bool preserveStudio = false)
    {
        if (_lightingSettingsSaver is null || !CanEditLightingSettings)
        {
            return;
        }

        IsLightingSettingsBusy = true;
        _operationSucceeded = false;
        OnPropertyChanged(nameof(OperationStatusText));
        try
        {
            if (!await _lightingSettingsSaver(
                    LightingEnabled,
                    ChromaOverrideEnabled,
                    cancellationToken))
            {
                throw new RazerHidProfileSaveException("RazerHid lighting settings could not be saved.");
            }

            if (LightingHardwareControlPolicy.IsDisabled)
            {
                _operationSucceeded = true;
                OnPropertyChanged(nameof(OperationStatusText));
                return;
            }

            if (preserveStudio)
            {
                _operationSucceeded = true;
                OnPropertyChanged(nameof(OperationStatusText));
                return;
            }

            await _lightingSettingsApplier(async () =>
            {
                if (!LightingEnabled)
                {
                    await DisableLightingAsync(cancellationToken);
                }
                else if (!await ApplyConfiguredLightingAsync(cancellationToken))
                {
                    return;
                }
                _operationSucceeded = true;
            }, cancellationToken);
            OnPropertyChanged(nameof(OperationStatusText));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
        }
        finally
        {
            LightingEnabled = _lightingEnabledResolver?.Invoke() ?? LightingEnabled;
            ChromaOverrideEnabled = _chromaOverrideResolver?.Invoke() ?? ChromaOverrideEnabled;
            IsLightingSettingsBusy = false;
        }
    }

    public Task ApplyLedStateAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return Task.CompletedTask;
        }
        var zone = SelectedLightingZone;
        var enabled = LedEnabled;
        return RunZoneWriteAsync(
            () => Connection.LightingZones.GetValueOrDefault(zone)?.CanWriteState == true &&
                !_unsupportedLedStateWrites.Contains(zone),
            () => IsLedStateBusy, value => IsLedStateBusy = value,
            async () =>
            {
                if (IsSelectedLightingPowerActive)
                {
                    await _service.SetLedStateAsync(Connection, Connection.Definition.DefaultStorage, zone, enabled, cancellationToken);
                    if (Connection.LightingZones.GetValueOrDefault(zone)?.CanReadState == true)
                        LedEnabled = await _service.GetLedStateAsync(Connection, Connection.Definition.DefaultStorage, zone, cancellationToken);
                }
                await SaveLightingProfileAsync(cancellationToken);
            }, cancellationToken,
            () =>
            {
                _unsupportedLedStateWrites.Add(zone);
                OnLightingSelectionChanged();
            });
    }

    public Task TriggerReactiveAsync(CancellationToken cancellationToken = default) =>
        LightingHardwareControlPolicy.IsDisabled
            ? Task.CompletedTask :
        RunWriteAsync(RazerHidBackendCapability.ReactiveTriggerWrite,
            () => IsLightingBusy, value => IsLightingBusy = value,
            () => _service.TriggerReactiveAsync(Connection, cancellationToken), cancellationToken);

    private async Task DisableLightingAsync(CancellationToken cancellationToken)
    {
        if (IsMouseDock)
        {
            if (_mouseDockLighting is not null)
                await _mouseDockLighting.ReleaseDockAsync(Connection, cancellationToken).ConfigureAwait(true);
        }
        await StopSoftwareLightingAsync(cancellationToken).ConfigureAwait(true);
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        var zone = SelectedLightingZone;
        var capabilities = SelectedZoneCapabilities;
        if (capabilities?.CanWriteState == true && !_unsupportedLedStateWrites.Contains(zone))
        {
            await _service.SetLedStateAsync(
                Connection,
                Connection.Definition.DefaultStorage,
                zone,
                false,
                cancellationToken);
            LedEnabled = false;
            _ledStateKnown = true;
            OnPropertyChanged(nameof(LedStateText));
            return;
        }

        if (Has(RazerHidBackendCapability.LightingEffectWrite) &&
            capabilities?.LightingEffects.Contains(RazerHidLightingEffect.Off) == true &&
            !_unsupportedLighting.Contains((zone, RazerHidLightingEffect.Off)))
        {
            await _service.SetLightingAsync(
                Connection,
                new RazerHidLightingSettings(
                    RazerHidLightingEffect.Off,
                    LightingSpeed,
                    LightingDirection,
                    ToRazerHidColor(PrimaryColor),
                    ToRazerHidColor(SecondaryColor),
                    null,
                    zone),
                cancellationToken);
        }
    }

    public async Task ApplyLightingAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            try
            {
                await SaveLightingProfileAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                HandleFailure(exception);
                return;
            }

            _operationSucceeded = true;
            OnPropertyChanged(nameof(OperationStatusText));
            return;
        }

        var zone = SelectedLightingZone;
        var effect = SelectedLightingEffect;
        if (LightingEnabled && IsSoftwareLightingEffect(effect))
        {
            await ApplySoftwareLightingAsync(effect, cancellationToken).ConfigureAwait(true);
            return;
        }
        if (LightingEnabled && IsMouseDockAutomated)
        {
            await ApplyMouseDockLightingAsync(cancellationToken).ConfigureAwait(true);
            return;
        }
        if (IsMouseDock)
        {
            if (_mouseDockLighting is not null)
                await _mouseDockLighting.ReleaseDockAsync(Connection, cancellationToken).ConfigureAwait(true);
        }

        // Discovery can briefly make every zone unwritable. Save the choice first so
        // that window cannot erase it; the next discovery replays the profile.
        try
        {
            await SaveLightingProfileAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
            return;
        }

        if (!LightingEnabled)
        {
            _operationSucceeded = true;
            OnPropertyChanged(nameof(OperationStatusText));
            return;
        }

        await RunZoneWriteAsync(
            () => Connection.Capabilities.Contains(RazerHidBackendCapability.LightingEffectWrite) &&
                Connection.LightingZones.TryGetValue(zone, out var capability) &&
                capability.LightingEffects.Contains(effect) && !_unsupportedLighting.Contains((zone, effect)),
            () => IsLightingBusy, value => IsLightingBusy = value,
            async () =>
            {
                if (IsSelectedLightingPowerActive)
                {
                    await StopSoftwareLightingAsync(cancellationToken).ConfigureAwait(false);
                    await _service.SetLightingAsync(Connection, new RazerHidLightingSettings(
                        effect,
                        LightingSpeed,
                        LightingDirection,
                        ToRazerHidColor(PrimaryColor),
                        ToRazerHidColor(SecondaryColor),
                        null,
                        zone, Brightness: EffectBrightness), cancellationToken);
                }
            },
            cancellationToken,
            () =>
            {
                _unsupportedLighting.Add((zone, effect));
                if (SelectedLightingZone == zone && SelectedLightingEffect == effect)
                    _selectedLightingEffect = LightingEffects.FirstOrDefault();
                OnLightingSelectionChanged();
            }).ConfigureAwait(true);
    }

    private async Task ApplyBrightnessEffectAsync(
        RazerHidLedZone zone, CancellationToken cancellationToken)
    {
        if (LightingHardwareControlPolicy.IsDisabled || !LightingEnabled ||
            !Connection.LightingZones.TryGetValue(zone, out var capabilities)) return;
        var effect = SelectedLightingEffect;
        if (IsSoftwareLightingEffect(effect))
        {
            await ApplySoftwareLightingAsync(effect, cancellationToken, persistProfile: false);
            return;
        }
        if (!capabilities.LightingEffects.Contains(effect) ||
            !Connection.Capabilities.Contains(RazerHidBackendCapability.LightingEffectWrite)) return;
        await StopSoftwareLightingAsync(cancellationToken).ConfigureAwait(true);
        await _service.SetLightingAsync(Connection, new RazerHidLightingSettings(
            effect, LightingSpeed, LightingDirection,
            ToRazerHidColor(PrimaryColor), ToRazerHidColor(SecondaryColor),
            null, zone, Brightness: EffectBrightness), cancellationToken).ConfigureAwait(true);
    }

    [NotProfileScoped]
    private async Task ApplyMouseDockLightingAsync(CancellationToken cancellationToken)
    {
        var profile = CreateLightingProfile();
        try
        {
            await SaveLightingProfileAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
            return;
        }

        await RunZoneWriteAsync(
            () => _mouseDockLighting is not null,
            () => IsLightingBusy, value => IsLightingBusy = value,
            async () => await _mouseDockLighting!.ApplyDockProfileAsync(
                Connection, profile, LightingEnabled, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(true);
    }

    private async Task ApplySoftwareLightingAsync(
        RazerHidLightingEffect effect,
        CancellationToken cancellationToken,
        bool persistProfile = true)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        if (_softwareLightingRuntime is null || !SupportsSoftwareLighting || !LightingEnabled)
        {
            await StopSoftwareLightingAsync(cancellationToken);
            return;
        }

        IsLightingBusy = true;
        _operationSucceeded = false;
        OnPropertyChanged(nameof(OperationStatusText));
        try
        {
            if (!IsSelectedLightingPowerActive)
            {
                if (persistProfile) await SaveLightingProfileAsync(cancellationToken);
                return;
            }
            await StopSoftwareLightingAsync(cancellationToken, restore: false);
            if (!_softwareCustomFrameActive)
            {
                _softwareLightingBaseline = await RazerHidLightingBaseline
                    .CaptureAsync(_service, Connection, cancellationToken);
                _softwareCustomFrameActive = true;
            }
            await _service.SetCustomFrameEffectAsync(Connection, cancellationToken);
            if (effect == RazerHidLightingEffect.SoftwareAudioMeter)
            {
                _softwareAudioInput = new WasapiAudioMeterAdapter();
                await _softwareAudioInput.StartAsync(cancellationToken);
            }

            ChromaFileFrameSource? chromaSource = null;
            if (effect == RazerHidLightingEffect.SoftwareChromaFile)
            {
                if (!TryLoadChromaAnimation())
                {
                    throw new InvalidOperationException(
                        "Import a .chroma animation before applying this effect.");
                }
                chromaSource = new ChromaFileFrameSource(_chromaAnimation!, useSourceFrames: true);
            }

            _softwareLightingElapsed = TimeSpan.Zero;
            _softwareLightingDelta = SoftwareLightingFrameInterval;
            _softwareAudioLevel = 0;
            var palette = CreateSoftwarePalette();
            var matrix = Connection.Definition.MatrixDimensions!;
            var previousTimestamp = Stopwatch.GetTimestamp();
            await _softwareLightingRuntime.StartOrReplaceAsync(
                token =>
                {
                    var timestamp = Stopwatch.GetTimestamp();
                    _softwareLightingDelta = Stopwatch.GetElapsedTime(previousTimestamp, timestamp);
                    previousTimestamp = timestamp;
                    _softwareLightingElapsed += _softwareLightingDelta;
                    if (chromaSource is not null)
                    {
                        return chromaSource.RenderAsync(_softwareLightingElapsed, token);
                    }
                    var frame = effect switch
                    {
                        RazerHidLightingEffect.SoftwareSpectrum =>
                            QuickLightingEngine.RenderSpectrum(_softwareLightingElapsed, matrix.Rows, matrix.Columns, palette),
                        RazerHidLightingEffect.SoftwareWave =>
                            RenderStudioSoftwareFrame(StudioEffectKind.Wave, palette, matrix.Rows, matrix.Columns),
                        RazerHidLightingEffect.SoftwareFire =>
                            QuickLightingEngine.RenderFire(_softwareLightingElapsed, 710, matrix.Rows, matrix.Columns, palette),
                        RazerHidLightingEffect.SoftwareWheel =>
                            QuickLightingEngine.RenderWheel(
                                _softwareLightingElapsed,
                                LightingDirection == 1
                                    ? QuickLightingDirection.Clockwise
                                    : QuickLightingDirection.CounterClockwise,
                                matrix.Rows, matrix.Columns, palette, LightingSpeed),
                        RazerHidLightingEffect.SoftwareAudioMeter => RenderSoftwareAudioFrame(palette),
                        RazerHidLightingEffect.SoftwareGradient =>
                            RenderStudioSoftwareFrame(StudioEffectKind.Gradient, palette, matrix.Rows, matrix.Columns),
                        RazerHidLightingEffect.SoftwareRipple =>
                            RenderStudioSoftwareFrame(StudioEffectKind.Ripple, palette, matrix.Rows, matrix.Columns),
                        RazerHidLightingEffect.SoftwareTidal =>
                            RenderStudioSoftwareFrame(StudioEffectKind.Tidal, palette, matrix.Rows, matrix.Columns),
                        RazerHidLightingEffect.SoftwareRadiate =>
                            RenderStudioSoftwareFrame(StudioEffectKind.Radiate, palette, matrix.Rows, matrix.Columns),
                        _ => throw new InvalidOperationException("Unsupported software lighting effect."),
                    };
                    return ValueTask.FromResult<IReadOnlyList<RazerRgb>>(frame);
                },
                chromaSource?.Rows ?? matrix.Rows,
                chromaSource?.Columns ?? matrix.Columns,
                SoftwareLightingFrameInterval,
                cancellationToken);

            if (persistProfile) await SaveLightingProfileAsync(cancellationToken);
            ErrorText = string.Empty;
            _operationSucceeded = true;
            OnPropertyChanged(nameof(OperationStatusText));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
        }
        finally
        {
            IsLightingBusy = false;
        }
    }

    private IReadOnlyList<RazerRgb> RenderSoftwareAudioFrame(LightingPalette palette)
    {
        var matrix = Connection.Definition.MatrixDimensions!;
        var level = _softwareAudioInput?.ReadLevel() ?? 0;
        _softwareAudioLevel = _softwareLightingElapsed <= SoftwareLightingFrameInterval
            ? level
            : QuickLightingEngine.SmoothAudioLevel(
                _softwareAudioLevel,
                level,
                _softwareLightingDelta);
        return QuickLightingEngine.RenderAudioMeter(
            _softwareAudioLevel,
            0,
            matrix.Rows,
            matrix.Columns,
            palette);
    }

    private LightingPalette CreateSoftwarePalette() => LightingPalette.Create(
        Dim(ToRazerRgb(PrimaryColor)),
        Dim(ToRazerRgb(SecondaryColor)),
        Dim(ToRazerRgb(TertiaryColor)));

    private static RazerRgb ToRazerRgb(Color color) => new(color.R, color.G, color.B);

    private RazerRgb Dim(RazerRgb color) => EffectBrightness == byte.MaxValue
        ? color
        : new RazerRgb(
            (byte)(color.Red * EffectBrightness / 255),
            (byte)(color.Green * EffectBrightness / 255),
            (byte)(color.Blue * EffectBrightness / 255));

    private PowerSourceKind SelectedLightingPowerState => _lightingPowerProfileIndex switch
    {
        1 => PowerSourceKind.FullPowerAdapter,
        2 => PowerSourceKind.LowPowerAdapter,
        3 => PowerSourceKind.Battery,
        _ => _powerStateProvider?.Invoke() ?? PowerSourceKind.Unknown,
    };

    private bool IsSelectedLightingPowerActive =>
        _lightingPowerProfileIndex == 0 ||
        SelectedLightingPowerState == (_powerStateProvider?.Invoke() ?? PowerSourceKind.Unknown);

    public bool IsLightingPowerProfileActive => IsSelectedLightingPowerActive;

    internal void ApplyConfiguredLightingToEditor()
    {
        var profile = _lightingProfileResolver?.Invoke(SelectedLightingPowerState, SelectedLightingZone);
        if (profile is not null)
        {
            ApplyLightingProfileToEditor(profile);
        }
    }

    private void ApplyLightingProfileToEditor(LightingProfile profile)
    {
        if (profile.Parameters.TryGetValue("zone", out var rawZone) &&
            byte.TryParse(rawZone, NumberStyles.Integer, CultureInfo.InvariantCulture, out var zoneValue) &&
            Enum.IsDefined(typeof(RazerHidLedZone), zoneValue) &&
            LightingZones.Contains((RazerHidLedZone)zoneValue))
        {
            SelectedLightingZone = (RazerHidLedZone)zoneValue;
        }

        if (Enum.TryParse<RazerHidLightingEffect>(profile.Effect, true, out var effect) &&
            LightingEffects.Contains(effect))
        {
            SelectedLightingEffect = effect;
            if (effect == RazerHidLightingEffect.Off)
            {
                LedEnabled = false;
            }
        }
        if (IsMouseDock)
        {
            var mode = RazerMouseDockLightingController.GetMode(profile);
            if (_mouseDockLightingMode != mode)
            {
                _mouseDockLightingMode = mode;
                OnPropertyChanged(nameof(MouseDockModeIndex));
                OnPropertyChanged(nameof(MouseDockLightingHelp));
                OnLightingSelectionChanged();
            }
        }

        if (TryGetByte(profile, "brightness", out var brightness))
        {
            Brightness = brightness;
            _brightnessKnown = true;
        }
        if (TryGetByte(profile, "speed", out var speed)) LightingSpeed = speed;
        if (TryGetByte(profile, "direction", out var direction)) LightingDirection = direction;
        if (profile.Parameters.TryGetValue("width", out var rawWidth) &&
            double.TryParse(rawWidth, NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
        {
            LightingWidth = width;
        }
        if (TryGetColor(profile, "color", out var primary)) PrimaryColor = ToColor(primary);
        if (TryGetColor(profile, "color2", out var secondary)) SecondaryColor = ToColor(secondary);
        if (TryGetColor(profile, "color3", out var tertiary)) TertiaryColor = ToColor(tertiary);
        if (profile.Parameters.TryGetValue("chromaAnimation", out var chromaFileName))
        {
            _chromaFileName = string.IsNullOrWhiteSpace(chromaFileName) ? null : chromaFileName;
            _chromaAnimation = null;
            TryLoadChromaAnimation();
        }
        if (profile.Parameters.TryGetValue("enabled", out var rawEnabled) &&
            bool.TryParse(rawEnabled, out var enabled)) LedEnabled = enabled;
        RememberLightingEditor();
    }

    private async Task ApplyLightingProfileToHardwareAsync(
        LightingProfile profile,
        CancellationToken cancellationToken)
    {
        var zone = SelectedLightingZone;
        var dockAutomated = IsMouseDock && RazerMouseDockLightingController.IsAutomatedProfile(profile);
        var effect = default(RazerHidLightingEffect);
        if (IsMouseDock)
        {
            if (_mouseDockLighting is not null)
                await _mouseDockLighting.ReleaseDockAsync(Connection, cancellationToken).ConfigureAwait(true);
        }
        if (dockAutomated)
        {
            await _mouseDockLighting!.ApplyDockProfileAsync(
                Connection, profile, LightingEnabled, cancellationToken).ConfigureAwait(true);
        }
        else if (Enum.TryParse(profile.Effect, true, out effect) &&
            IsSoftwareLightingEffect(effect))
        {
            await ApplySoftwareLightingAsync(effect, cancellationToken).ConfigureAwait(true);
        }
        else if (Enum.TryParse<RazerHidLightingEffect>(profile.Effect, true, out effect) &&
            Connection.LightingZones.TryGetValue(zone, out var capabilities) &&
            capabilities.LightingEffects.Contains(effect) &&
            Has(RazerHidBackendCapability.LightingEffectWrite) &&
            !_unsupportedLighting.Contains((zone, effect)))
        {
            try
            {
                await StopSoftwareLightingAsync(cancellationToken).ConfigureAwait(true);
                await _service.SetLightingAsync(Connection, new RazerHidLightingSettings(
                    effect,
                    LightingSpeed,
                    LightingDirection,
                    ToRazerHidColor(PrimaryColor),
                    ToRazerHidColor(SecondaryColor),
                    null,
                    zone, Brightness: EffectBrightness), cancellationToken);
            }
            catch (NotSupportedException)
            {
                _unsupportedLighting.Add((zone, effect));
                if (SelectedLightingEffect == effect)
                    _selectedLightingEffect = LightingEffects.FirstOrDefault();
                OnLightingSelectionChanged();
            }
        }

        if (TryGetByte(profile, "brightness", out var brightness) &&
            !UsesSoftwareBrightness &&
            Connection.LightingZones.GetValueOrDefault(zone)?.CanWriteBrightness == true &&
            !_unsupportedBrightnessWrites.Contains(zone))
        {
            try
            {
                await _service.SetBrightnessAsync(Connection, brightness,
                    Connection.Definition.DefaultStorage, zone, cancellationToken);
            }
            catch (NotSupportedException)
            {
                _unsupportedBrightnessWrites.Add(zone);
                OnLightingSelectionChanged();
            }
        }

        var stateEnabled = effect == RazerHidLightingEffect.Off
            ? false
            : profile.Parameters.TryGetValue("enabled", out var rawEnabled) &&
                bool.TryParse(rawEnabled, out var enabled)
                ? enabled
                : (bool?)null;
        if (stateEnabled is bool enabledState &&
            Connection.LightingZones.GetValueOrDefault(zone)?.CanWriteState == true &&
            !_unsupportedLedStateWrites.Contains(zone))
        {
            try
            {
                await _service.SetLedStateAsync(Connection,
                    Connection.Definition.DefaultStorage, zone, enabledState, cancellationToken);
            }
            catch (NotSupportedException)
            {
                _unsupportedLedStateWrites.Add(zone);
                OnLightingSelectionChanged();
            }
        }
    }

    private async Task SaveLightingProfileAsync(CancellationToken cancellationToken)
    {
        var profile = CreateLightingProfile();
        var wristRest = (WristRestEnabled, WristRestColor);
        if (_lightingProfileSaver is not null)
        {
            if (!await _lightingProfileSaver(
                SelectedLightingPowerState,
                SelectedLightingZone,
                profile,
                cancellationToken))
            {
                throw new RazerHidProfileSaveException("RazerHid lighting profile could not be saved.");
            }
        }
        // Keep the saved snapshot as the baseline: an edit made while the save was
        // awaiting persistence is still unsaved and must not be folded into it.
        _lightingEditorBaseline = profile;
        _wristRestEditorBaseline = wristRest;
    }

    private LightingProfile CreateLightingProfile()
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["zone"] = ((byte)SelectedLightingZone).ToString(CultureInfo.InvariantCulture),
            ["brightness"] = Brightness.ToString(CultureInfo.InvariantCulture),
            ["speed"] = LightingSpeed.ToString(CultureInfo.InvariantCulture),
            ["direction"] = LightingDirection.ToString(CultureInfo.InvariantCulture),
            ["width"] = LightingWidth.ToString(CultureInfo.InvariantCulture),
            ["color"] = FormatColor(ToRazerHidColor(PrimaryColor)),
            ["color2"] = FormatColor(ToRazerHidColor(SecondaryColor)),
            ["color3"] = FormatColor(ToRazerHidColor(TertiaryColor)),
            ["enabled"] = LedEnabled.ToString(CultureInfo.InvariantCulture),
            ["chromaAnimation"] = _chromaFileName ?? string.Empty,
        };
        if (IsMouseDock)
        {
            parameters["mouseDockMode"] = _mouseDockLightingMode.ToString();
        }
        return new LightingProfile { Effect = SelectedLightingEffect.ToString(), Parameters = parameters };
    }

    private static bool TryGetByte(LightingProfile profile, string key, out byte value)
    {
        value = 0;
        return profile.Parameters.TryGetValue(key, out var raw) &&
            byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetColor(LightingProfile profile, string key, out RazerHidColor color)
    {
        color = default;
        if (!profile.Parameters.TryGetValue(key, out var raw) || raw.Length != 6 ||
            !byte.TryParse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red) ||
            !byte.TryParse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green) ||
            !byte.TryParse(raw[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
        {
            return false;
        }

        color = new RazerHidColor(red, green, blue);
        return true;
    }

    private static string FormatColor(RazerHidColor color) =>
        $"{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
}
