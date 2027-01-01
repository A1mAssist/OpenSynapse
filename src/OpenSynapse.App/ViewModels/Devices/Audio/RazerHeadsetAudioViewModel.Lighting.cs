using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private readonly record struct NariEffect(RazerChromaEffect Mode, Color Primary, Color Secondary);
    private NariEffect? _confirmedNariEffect;
    private byte? _confirmedNariBrightness;

    private void ShowNariEffect(NariEffect effect)
    {
        SelectedLightingEffectIndex = Array.IndexOf(LightingEffects, effect.Mode);
        PrimaryColor = effect.Primary;
        SecondaryColor = effect.Secondary;
        _confirmedNariEffect = effect;
    }

    private Task WriteNariEffectAsync(NariEffect effect, CancellationToken token) =>
        WriteChromaEffectHardwareAsync(effect.Mode, effect.Primary, effect.Secondary, 0, token);

    // The two Apply buttons commit independently. Keep the last confirmed hardware
    // state separate from both the draft on the page and the saved profile fields.
    private async Task ApplyNariLightingAsync(bool brightnessOnly, CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return;
        var previousBrightness = _confirmedNariBrightness;
        var previousEffect = _confirmedNariEffect;
        var brightness = (byte)Math.Round(Brightness);
        var effect = new NariEffect(LightingEffects[SelectedLightingEffectIndex], PrimaryColor, SecondaryColor);
        int? savedBrightness = null;
        string? savedEffect = null;
        Dictionary<string, string>? savedParameters = null;

        void RestorePage()
        {
            if (brightnessOnly)
            {
                if (previousBrightness.HasValue) Brightness = previousBrightness.Value;
            }
            else if (previousEffect.HasValue) ShowNariEffect(previousEffect.Value);
        }

        async Task RestoreHardwareAsync(CancellationToken token)
        {
            if (brightnessOnly)
            {
                if (previousBrightness.HasValue)
                    await WriteChromaBrightnessHardwareAsync(previousBrightness.Value, token);
            }
            else if (previousEffect.HasValue) await WriteNariEffectAsync(previousEffect.Value, token);
            else await StopSoftwareEffectCoreAsync();
        }

        try
        {
            if (brightnessOnly) await WriteChromaBrightnessHardwareAsync(brightness, cancellationToken);
            else await WriteNariEffectAsync(effect, cancellationToken);

            if (!await SaveHeadsetSettingAsync(settings =>
                {
                    if (brightnessOnly)
                    {
                        savedBrightness = settings.ChromaBrightness;
                        settings.ChromaBrightness = brightness;
                        return;
                    }
                    savedEffect = settings.ChromaEffect;
                    savedParameters = settings.ChromaParameters;
                    settings.ChromaEffect = effect.Mode.ToString();
                    settings.ChromaParameters = new()
                    {
                        ["primary"] = $"{effect.Primary.R:X2}{effect.Primary.G:X2}{effect.Primary.B:X2}",
                        ["secondary"] = $"{effect.Secondary.R:X2}{effect.Secondary.G:X2}{effect.Secondary.B:X2}",
                    };
                }, settings =>
                {
                    if (brightnessOnly) settings.ChromaBrightness = savedBrightness;
                    else (settings.ChromaEffect, settings.ChromaParameters) = (savedEffect, savedParameters);
                }, RestorePage, RestoreHardwareAsync, cancellationToken)) return;

            if (brightnessOnly) _confirmedNariBrightness = brightness;
            else _confirmedNariEffect = effect;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestorePage();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"avnera lighting write failed: {exception.Message}");
            RestorePage();
            ErrorText = AppStrings.Text("RazerHeadsetTransportUnavailable");
            if (!brightnessOnly && previousEffect is { } old &&
                (UsesFrameOutput(old.Mode) || UsesFrameOutput(effect.Mode)))
            {
                try { await RestoreHardwareAsync(cancellationToken); }
                catch (Exception restore) when (IsExpectedException(restore))
                {
                    _diagnostic?.Invoke($"avnera lighting restore failed: {restore.Message}");
                }
            }
        }
        finally { IsBusy = false; }
    }

    [ProfileSetting("headset.lighting.brightness", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMatrixBrightnessAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        if (IsNariUltimate)
        {
            await ApplyNariLightingAsync(brightnessOnly: true, cancellationToken);
            return;
        }
        if (IsAvnera65)
        {
            var previousBrightness = Brightness;
            if (!await RunAvneraWriteAsync(
                    (service, token) => service.SetChromaBrightnessAsync(
                        (byte)Math.Round(Brightness), token),
                    cancellationToken))
            {
                return;
            }

            await SaveHeadsetSettingAsync(
                settings => settings.ChromaBrightness = (int)Math.Round(Brightness),
                settings => settings.ChromaBrightness = (int)Math.Round(previousBrightness),
                () => Brightness = previousBrightness,
                token => WriteChromaBrightnessHardwareAsync(previousBrightness, token),
                cancellationToken);
            return;
        }

        var previous = Brightness;
        var applied = false;
        await RunChromaWriteAsync(
            async (service, token) =>
            {
                await service.SetBrightnessAsync((byte)Math.Round(Brightness), token);
                applied = true;
            },
            cancellationToken);
        if (!applied) return;

        await SaveHeadsetSettingAsync(
            settings => settings.ChromaBrightness = (int)Math.Round(Brightness),
            settings => settings.ChromaBrightness = (int)Math.Round(previous),
            () => Brightness = previous,
            token => OpenChromaService().SetBrightnessAsync((byte)Math.Round(previous), token),
            cancellationToken);
    }

    [ProfileSetting("headset.lighting.effect", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMatrixLightingAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        if (IsNariUltimate)
        {
            await ApplyNariLightingAsync(brightnessOnly: false, cancellationToken);
            return;
        }
        if (IsAvnera65)
        {
            var previousAvneraIndex = SelectedLightingEffectIndex;
            var previousAvneraPrimary = PrimaryColor;
            var previousAvneraSecondary = SecondaryColor;
            var previousAvneraDirection = SelectedWaveDirectionIndex;
            var avneraEffect = LightingEffects[SelectedLightingEffectIndex];
            if (!await RunAvneraWriteAsync(
                    (service, token) => service.SetChromaEffectAsync(
                        avneraEffect, PrimaryColor.R, PrimaryColor.G, PrimaryColor.B, token),
                    cancellationToken))
            {
                return;
            }

            await SaveHeadsetSettingAsync(
                settings =>
                {
                    settings.ChromaEffect = avneraEffect.ToString();
                    settings.ChromaParameters = new Dictionary<string, string>
                    {
                        ["primary"] = $"{PrimaryColor.R:X2}{PrimaryColor.G:X2}{PrimaryColor.B:X2}",
                        ["secondary"] = $"{SecondaryColor.R:X2}{SecondaryColor.G:X2}{SecondaryColor.B:X2}",
                        ["direction"] = SelectedWaveDirectionIndex.ToString(),
                    };
                },
                settings =>
                {
                    settings.ChromaEffect = LightingEffects[previousAvneraIndex].ToString();
                    settings.ChromaParameters = new Dictionary<string, string>
                    {
                        ["primary"] = $"{previousAvneraPrimary.R:X2}{previousAvneraPrimary.G:X2}{previousAvneraPrimary.B:X2}",
                        ["secondary"] = $"{previousAvneraSecondary.R:X2}{previousAvneraSecondary.G:X2}{previousAvneraSecondary.B:X2}",
                        ["direction"] = previousAvneraDirection.ToString(),
                    };
                },
                () =>
                {
                    SelectedLightingEffectIndex = previousAvneraIndex;
                    PrimaryColor = previousAvneraPrimary;
                    SecondaryColor = previousAvneraSecondary;
                    SelectedWaveDirectionIndex = previousAvneraDirection;
                },
                token => WriteChromaEffectHardwareAsync(
                    LightingEffects[previousAvneraIndex], previousAvneraPrimary, previousAvneraSecondary,
                    previousAvneraDirection, token),
                cancellationToken);
            return;
        }

        var previousEffectIndex = SelectedLightingEffectIndex;
        var previousPrimary = PrimaryColor;
        var previousSecondary = SecondaryColor;
        var previousDirection = SelectedWaveDirectionIndex;
        var previousEffect = LightingEffects[previousEffectIndex];
        var effect = LightingEffects[SelectedLightingEffectIndex];
        if (IsJolie && IsSoftwareRenderedEffect(effect))
        {
            if (!await RunSoftwareEffectAsync(
                    effect, previousEffect, previousPrimary, previousSecondary, previousDirection,
                    cancellationToken))
            {
                SelectedLightingEffectIndex = previousEffectIndex;
                return;
            }
        }
        else
        {
            await StopSoftwareEffectCoreAsync(fadeOut: true);
            var applied = false;
            await RunChromaWriteAsync(async (service, token) =>
            {
                await WriteChromaEffectAsync(service, effect, PrimaryColor, SecondaryColor, token);
                applied = true;
            }, cancellationToken);
            if (!applied) return;
        }

        await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.ChromaEffect = effect.ToString();
                settings.ChromaParameters = new Dictionary<string, string>
                {
                    ["primary"] = $"{PrimaryColor.R:X2}{PrimaryColor.G:X2}{PrimaryColor.B:X2}",
                    ["secondary"] = $"{SecondaryColor.R:X2}{SecondaryColor.G:X2}{SecondaryColor.B:X2}",
                    ["direction"] = SelectedWaveDirectionIndex.ToString(),
                };
            },
            settings =>
            {
                settings.ChromaEffect = LightingEffects[previousEffectIndex].ToString();
                settings.ChromaParameters = new Dictionary<string, string>
                {
                    ["primary"] = $"{previousPrimary.R:X2}{previousPrimary.G:X2}{previousPrimary.B:X2}",
                    ["secondary"] = $"{previousSecondary.R:X2}{previousSecondary.G:X2}{previousSecondary.B:X2}",
                    ["direction"] = previousDirection.ToString(),
                };
            },
            () =>
            {
                SelectedLightingEffectIndex = previousEffectIndex;
                PrimaryColor = previousPrimary;
                SecondaryColor = previousSecondary;
                SelectedWaveDirectionIndex = previousDirection;
            },
            token => RestoreEffectAsync(
                previousEffect, previousPrimary, previousSecondary, previousDirection, token),
            cancellationToken);
    }

    [ProfileSetting("headset.auto-sleep", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyAutoSleepAsync(CancellationToken cancellationToken = default)
    {
        if (IsCarol) { await SaveCarolPowerAsync(cancellationToken); return; }
        if (!IsJolie || !BeginOperation()) return;

        var (previousEnabled, previousIndex) = ConfirmedAudioValue(
            HeadsetAudioSetting.AutoSleep, (AutoSleepEnabled, SelectedAutoSleepMinutesIndex));
        var minutes = AutoSleepMinutes;
        try
        {
            var power = new RazerMakoXPowerService(_connection.DevicePath, _diagnostic);
            var previousHardware = await power.ReadAsync(cancellationToken);
            await power.SetAsync(AutoSleepEnabled, minutes, cancellationToken);
            var applied = await power.ReadAsync(cancellationToken);
            if (applied.Enabled != AutoSleepEnabled || Math.Abs(applied.Minutes - minutes) > 1)
            {
                throw new InvalidOperationException(
                    $"Mako X reported auto sleep {applied.Enabled}/{applied.Minutes} min instead of {AutoSleepEnabled}/{minutes} min.");
            }

            AutoSleepEnabled = applied.Enabled;
            SelectAutoSleepMinutes(applied.Minutes);
            ConfirmAudioSetting(HeadsetAudioSetting.AutoSleep, (AutoSleepEnabled, SelectedAutoSleepMinutesIndex));
            if (!await SaveHeadsetSettingAsync(
                settings =>
                {
                    settings.AutoSleepEnabled = applied.Enabled;
                    settings.AutoShutdownMinutes = applied.Minutes;
                },
                settings =>
                {
                    settings.AutoSleepEnabled = previousEnabled;
                    settings.AutoShutdownMinutes = AutoSleepMinuteChoices[previousIndex];
                },
                () =>
                {
                    ConfirmAudioSetting(HeadsetAudioSetting.AutoSleep, (previousEnabled, previousIndex));
                    AutoSleepEnabled = previousEnabled;
                    SelectedAutoSleepMinutesIndex = previousIndex;
                },
                token => new RazerMakoXPowerService(_connection.DevicePath, _diagnostic)
                    .SetAsync(previousHardware.Enabled, previousHardware.Minutes, token),
                cancellationToken)) return;
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            AutoSleepEnabled = previousEnabled;
            SelectedAutoSleepMinutesIndex = previousIndex;
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task WriteChromaEffectAsync(
        IRazerHeadsetLightingService service,
        RazerChromaEffect effect,
        Color primary,
        Color secondary,
        CancellationToken cancellationToken)
    {
        if (effect == RazerChromaEffect.CustomFrame ||
            (service is RazerMakoXChromaService && IsSoftwareRenderedEffect(effect)))
        {
            throw new InvalidOperationException(
                $"{effect} is rendered as frames by the software effect pump.");
        }

        var colors = effect switch
        {
            RazerChromaEffect.Static => new byte[] { primary.R, primary.G, primary.B },
            // Synapse's Joliet defaults send one color for Breathing.
            RazerChromaEffect.Breathing when service is RazerMakoXChromaService =>
                [primary.R, primary.G, primary.B],
            RazerChromaEffect.Breathing =>
                [primary.R, primary.G, primary.B, secondary.R, secondary.G, secondary.B],
            RazerChromaEffect.Starlight => new byte[] { primary.R, primary.G, primary.B },
            _ => [],
        };
        await service.SetEffectAsync(effect, colors, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<bool> TurnOffLightingForShutdownAsync(
        CancellationToken cancellationToken = default, bool fadeOut = true)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return false;
        }
        if (IsNariUltimate)
        {
            // Only suspend our frame stream. A static colour read from the
            // headset may have no saved profile to restore when the display wakes.
            if (!Runtime.Lighting.HasPump) return false;
            await StopSoftwareEffectCoreAsync();
            try
            {
                await using var service = OpenAvneraService();
                await service.SetChromaEffectAsync(RazerChromaEffect.Off, 0, 0, 0, cancellationToken);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                // The stream is already suspended and must still be resumed.
                _diagnostic?.Invoke($"avnera lighting suspend: {exception.Message}");
            }
            return true;
        }
        // Mako X keeps the 0x0F Chroma channel on the audio HID collection.
        if (!IsJolie)
        {
            return false;
        }

        await StopSoftwareEffectCoreAsync(fadeOut);
        await OpenChromaService()
            .SetEffectAsync(RazerChromaEffect.Off, [], cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Hands the headset to Lighting Studio: stop the device-page frame pump
    /// before Studio enters CustomFrame, otherwise both pumps overwrite each other.
    /// </summary>
    internal Task StopSoftwareEffectForExternalAsync() =>
        IsJolie || IsNariUltimate ? StopSoftwareEffectCoreAsync(fadeOut: IsJolie) : Task.CompletedTask;

    private async Task ApplyPersistedMatrixLightingAsync(
        HeadsetProfileSettings profile,
        CancellationToken cancellationToken)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        var restoreSoftwareEffect = false;
        if (!string.IsNullOrWhiteSpace(profile.ChromaEffect) &&
            Enum.TryParse<RazerChromaEffect>(profile.ChromaEffect, ignoreCase: true, out var effect) &&
            LightingEffects.Contains(effect))
        {
            var primary = TryGetChromaColor(profile.ChromaParameters, "primary", PrimaryColor);
            var secondary = TryGetChromaColor(profile.ChromaParameters, "secondary", SecondaryColor);
            if (profile.ChromaParameters is { } parameters &&
                parameters.TryGetValue("direction", out var direction) &&
                int.TryParse(direction, out var directionIndex))
            {
                SelectedWaveDirectionIndex = directionIndex;
            }
            try
            {
                // On a wireless reconnect the old pump can still be alive while
                // the headset has forgotten CustomFrame. Re-arm it explicitly.
                if (IsNariUltimate)
                {
                    var requested = new NariEffect(effect, primary, secondary);
                    await WriteNariEffectAsync(requested, cancellationToken);
                    ShowNariEffect(requested);
                }
                else
                {
                    if (!IsSoftwareRenderedEffect(effect))
                    {
                        await StopSoftwareEffectCoreAsync();
                        await WriteChromaEffectHardwareAsync(
                            effect, primary, secondary, SelectedWaveDirectionIndex, cancellationToken);
                    }
                    SelectedLightingEffectIndex = Array.IndexOf(LightingEffects, effect);
                    PrimaryColor = primary;
                    SecondaryColor = secondary;
                    restoreSoftwareEffect = IsSoftwareRenderedEffect(effect);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"profile headset.lighting.effect: {exception.Message}");
                if (IsNariUltimate) ErrorText = AppStrings.Text("RazerHeadsetTransportUnavailable");
            }
        }
        else if (IsNariUltimate && Runtime.Lighting.HasPump)
        {
            await StopSoftwareEffectCoreAsync();
        }

        if (profile.ChromaBrightness is int brightness)
        {
            var applied = (byte)Math.Clamp(brightness, 0, 100);
            try
            {
                await WriteChromaBrightnessHardwareAsync(applied, cancellationToken);
                Brightness = applied;
                if (IsNariUltimate) _confirmedNariBrightness = applied;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"profile headset.lighting.brightness: {exception.Message}");
                if (IsNariUltimate) ErrorText = AppStrings.Text("RazerHeadsetTransportUnavailable");
            }
        }

        if (restoreSoftwareEffect)
        {
            try
            {
                // The frame pump does not survive a restart; replay the saved effect now.
                await ResumeSoftwareEffectIfNeededAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"profile headset.lighting.resume: {exception.Message}");
            }
        }
    }

    [NotProfileScoped]
    private async Task ApplyPersistedJolietPowerAsync(
        HeadsetProfileSettings profile,
        CancellationToken cancellationToken)
    {
        var minutes = profile.AutoShutdownMinutes;
        var enabled = profile.AutoSleepEnabled;
        if (minutes is null && enabled is null)
        {
            return;
        }

        var appliedMinutes = Math.Clamp(
            minutes is > 0 ? minutes.Value : AutoSleepMinuteChoices[_selectedAutoSleepMinutesIndex],
            15,
            60);
        var appliedEnabled = enabled ?? (minutes is > 0);
        try
        {
            await new RazerMakoXPowerService(_connection.DevicePath, _diagnostic)
                .SetAsync(appliedEnabled, appliedMinutes, cancellationToken);
            AutoSleepEnabled = appliedEnabled;
            SelectAutoSleepMinutes(appliedMinutes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"profile headset.auto-sleep: {exception.Message}");
        }
    }

    private void SelectAutoSleepMinutes(int minutes) =>
        SelectedAutoSleepMinutesIndex = Math.Clamp(
            (int)Math.Round((minutes - AutoSleepMinuteChoices[0]) / 5d), 0,
            AutoSleepMinuteChoices.Length - 1);

    private static Color TryGetChromaColor(
        IReadOnlyDictionary<string, string>? parameters,
        string key,
        Color fallback)
    {
        if (parameters is null)
        {
            return fallback;
        }

        foreach (var (name, value) in parameters)
        {
            if (!string.Equals(name, key, StringComparison.OrdinalIgnoreCase) ||
                value is not { Length: 6 } ||
                !uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                continue;
            }

            return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        return fallback;
    }
}

