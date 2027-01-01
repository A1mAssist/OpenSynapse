using Microsoft.UI.Xaml;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    [ProfileSetting("headset.eq.preset", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyEqPresetAsync(CancellationToken cancellationToken = default)
    {
        if (IsMarciAudio) { await SaveMarciEqAsync(false, cancellationToken); return; }
        if (IsCarol) { await SaveCarolEqAsync(false, cancellationToken); return; }
        if (IsKrakenBase) return;
        if (IsGip && !RazerGipHeadsetProtocol.SupportsEqPreset(_connection.ProductId)) return;
        var previousIndex = ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        var previous = ActivePresets[previousIndex].Value;
        var preset = ActivePresets[SelectedEqPresetIndex].Value;
        RazerValkyrieEqSelection? selection = null;
        ThxAudioState? previousThx = null;
        ThxAudioStatus? thxStatus = null;
        var applied = _connection.Transport switch
        {
            RazerHeadsetAudioTransport.Jolie64 =>
                await RunMxicWriteAsync(
                    (service, token) => service.SetCustomEqAsync(
                        preset,
                        JolietCurveForPreset(preset).Select(ToFirmwareBand).ToArray(),
                        token),
                    cancellationToken),
            RazerHeadsetAudioTransport.Mxic64 or RazerHeadsetAudioTransport.ValkyrieT3Feature64 =>
                await RunMxicWriteAsync((service, token) => service.SetEqPresetAsync(preset, token), cancellationToken),
            RazerHeadsetAudioTransport.Gip60 =>
                await RunMxicWriteAsync((service, token) => service.SetEqPresetAsync(preset, token), cancellationToken),
            RazerHeadsetAudioTransport.Valkyrie64 or RazerHeadsetAudioTransport.Billie64 =>
                await RunValkyrieWriteAsync(async (service, token) =>
                {
                    previousThx = await ReadThxRenderEqSnapshotAsync(token);
                    selection = await service.ReadEqSelectionAsync(token);
                    await service.SetEqPresetAsync(preset, token);
                    if (previousThx is null) return;
                    try
                    {
                        var equalizer = await service.ReadEqualizerAsync(10, token);
                        if (equalizer.Preset != preset || equalizer.Bands is not { Count: 10 } currentBands)
                        {
                            throw new IOException("EQ preset curve readback did not match the selected preset.");
                        }
                        thxStatus = await ApplyThxRenderEqAsync(
                            previousThx, preset, currentBands.Select(FromFirmwareBand).ToArray(), token);
                    }
                    catch (Exception original)
                    {
                        var failures = new List<string>();
                        if (selection is not null)
                        {
                            try { await service.RestoreEqSelectionAsync(selection, CancellationToken.None); }
                            catch (Exception error) { failures.Add(error.Message); }
                        }
                        try { await RestoreThxRenderEqAsync(previousThx, CancellationToken.None); }
                        catch (Exception error) { failures.Add(error.Message); }
                        if (failures.Count > 0)
                        {
                            throw new InvalidOperationException(
                                $"EQ preset edit failed: {original.Message}. Restore failed: {string.Join("; ", failures)}",
                                original);
                        }
                        throw;
                    }
                }, cancellationToken),
            _ => await RunWriteAsync(async (service, token) =>
            {
                if (IsNommoV2Audio)
                {
                    previous = (await service.ReadStateAsync(token)).EqPreset
                        ?? throw new IOException("Nommo EQ preset could not be read.");
                    previousIndex = Array.FindIndex(ActivePresets, item => item.Value == previous);
                }
                await service.SetEqPresetAsync(preset, token);
            }, cancellationToken),
        };
        if (!applied)
        {
            if (IsNommoV2Audio) SelectedEqPresetIndex = previousIndex;
            return;
        }

        var persistedPreset = IsNommoV2Audio ? ResolveHeadsetProfileSettings()?.EqPreset : null;
        var thxSettingsBefore = thxStatus is null ? null : ResolveHeadsetProfileSettings();
        var storedThxPreset = thxSettingsBefore?.ThxPreset;
        var storedThxBands = thxSettingsBefore?.ThxBands;
        var storedThxBanks = thxSettingsBefore?.ThxBandsByPreset;
        var appliedThxState = thxStatus?.State;
        var thxPresetToStore = appliedThxState?.SelectedPresetId;
        var thxLevels = appliedThxState is { EqualizerBands.Count: 10 }
            ? appliedThxState.EqualizerBands.Select(band => band.GainDb).ToArray()
            : null;
        var saved = await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.EqPreset = preset.ToString("X2");
                if (thxPresetToStore is not null && thxLevels is not null)
                {
                    settings.ThxPreset = thxPresetToStore;
                    settings.ThxBands = ToThxBandMap(thxLevels);
                    settings.ThxBandsByPreset = new(
                        settings.ThxBandsByPreset ?? [], StringComparer.OrdinalIgnoreCase)
                    {
                        [thxPresetToStore] = ToThxBandMap(thxLevels),
                    };
                }
            },
            settings =>
            {
                settings.EqPreset = IsNommoV2Audio ? persistedPreset : previous.ToString("X2");
                if (thxPresetToStore is not null && thxLevels is not null)
                {
                    settings.ThxPreset = storedThxPreset;
                    settings.ThxBands = storedThxBands;
                    settings.ThxBandsByPreset = storedThxBanks;
                }
            },
            () =>
            {
                SelectedEqPresetIndex = previousIndex;
                if (IsJolie) ApplyJolietCurve(JolietCurveForPreset(previous));
            },
            async token =>
            {
                Exception? rollbackFailure = null;
                try
                {
                    if (IsJolie) await WriteCustomEqHardwareAsync(
                        previous, JolietCurveForPreset(previous).Select(ToFirmwareBand).ToArray(), token);
                    else await WriteEqPresetHardwareAsync(previous, token);
                }
                catch (Exception error) { rollbackFailure = error; }
                try { await RestoreValkyrieEqSelectionAsync(selection); }
                catch (Exception error) { rollbackFailure ??= error; }
                if (previousThx is not null)
                {
                    try { ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, token)); }
                    catch (Exception error) { rollbackFailure ??= error; }
                }
                if (rollbackFailure is not null) throw rollbackFailure;
            },
            cancellationToken);
        if (!saved) return;

        _eqReadback.AcceptPreset(Array.FindIndex(ActivePresets, item => item.Value == preset)
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
        ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, Array.FindIndex(ActivePresets, item => item.Value == preset));
        if (thxStatus is not null) ApplyThxStatus(thxStatus);

        if (IsJolie)
        {
            ApplyJolietCurve(JolietCurveForPreset(preset));
            HoldJolietReadback();
        }
        else
        {
            // The ten-band card shows the active preset's curve, so switching
            // presets has to reload it or Custom keeps the previous preset's bands.
            await RefreshEqBandsAsync(cancellationToken);
        }
    }

    [ProfileSetting("headset.eq.bands", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyEqBandsAsync(CancellationToken cancellationToken = default)
    {
        if (IsNommoV2Audio) return;
        if (IsMarciAudio) { await SaveMarciEqAsync(true, cancellationToken); return; }
        if (IsCarol) { await SaveCarolEqAsync(true, cancellationToken); return; }
        if (RazerHeadsetEqCatalog.HasPresetBanks(_connection.ProductId))
        {
            await ApplyOnboardEqBandsAsync(cancellationToken);
            return;
        }
        var previousPresetIndex = ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        var previousPreset = ActivePresets[previousPresetIndex].Value;
        var previousBands = ConfirmedAudioValue(HeadsetAudioSetting.EqBands,
            EqBands.Select(band => band.Level).ToArray());
        var requestedLevels = EqBands.Select(band => band.Level).ToArray();
        var bands = requestedLevels.Select(ToFirmwareBand).ToArray();
        var customIndex = Array.FindIndex(ActivePresets, preset => preset.Key == "RazerHeadsetPresetCustom");
        var customPreset = customIndex >= 0 ? ActivePresets[customIndex].Value : (byte)0;
        var applied = false;
        switch (bands.Length)
        {
            case 10 when IsT3:
                applied = await RunMxicWriteAsync((service, token) => service.SetEqBandsAsync(bands, token), cancellationToken);
                break;
            case 5 or 10 when IsMxic:
                // The firmware only makes the edited curve audible when the selected preset
                // is Custom; write that selection before the ten values, as Razer's UI does.
                applied = await RunMxicWriteAsync((service, token) => service.SetCustomEqAsync(customPreset, bands, token), cancellationToken);
                break;
            case 10 when IsValkyrie:
                applied = await RunValkyrieWriteAsync((service, token) => service.SetCustomEqAsync(customPreset, bands, token), cancellationToken);
                break;
            case 10 or 8 when IsFeature91:
                applied = await RunWriteAsync((service, token) => service.SetCustomEqAsync(customPreset, bands, token), cancellationToken);
                break;
            case 10 or 8 when IsProtocol25:
                applied = await RunWriteAsync((service, token) => service.SetCustomEqAsync(customPreset, bands, token), cancellationToken);
                break;
            default:
                return;
        }

        if (applied && customIndex >= 0)
        {
            ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, customIndex);
            SelectedEqPresetIndex = customIndex;
        }
        if (!applied) return;

        var saved = await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.EqBands = ToBandMap(EqBands.Select(band => band.Level));
                if (IsGip) settings.EqBandsTenths = ToBandMap(EqBands.Select(band => band.Level * 10));
                if (customIndex >= 0)
                {
                    settings.EqPreset = customPreset.ToString("X2");
                }
            },
            settings =>
            {
                settings.EqBands = ToBandMap(previousBands);
                if (IsGip) settings.EqBandsTenths = ToBandMap(previousBands.Select(level => level * 10));
                settings.EqPreset = previousPreset.ToString("X2");
            },
            () =>
            {
                ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, previousPresetIndex);
                ConfirmAudioSetting(HeadsetAudioSetting.EqBands, previousBands);
                for (var index = 0; index < previousBands.Length && index < EqBands.Count; index++)
                {
                    EqBands[index].Level = previousBands[index];
                }
                SelectedEqPresetIndex = previousPresetIndex;
            },
            token => WriteCustomEqHardwareAsync(
                previousPreset,
                previousBands.Select(ToFirmwareBand).ToArray(),
                token),
            cancellationToken);
        if (saved && IsJolie)
        {
            _jolietCustomBands = EqBands.Select(band => band.Level).ToArray();
            _hasJolietCustomBands = true;
            HoldJolietReadback();
        }
        if (saved)
        {
            var index = customIndex >= 0 ? customIndex : previousPresetIndex;
            _eqReadback.Accept(index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                requestedLevels);
            ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, index);
            ConfirmAudioSetting(HeadsetAudioSetting.EqBands, requestedLevels);
        }
    }
    [ProfileSetting("headset.microphone", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicrophoneAsync(CancellationToken cancellationToken = default)
    {
        if (IsSeirenMini && _seirenMiniState is { } confirmed)
        {
            if (SeirenMiniProfileEdit.MicrophoneChange(confirmed, (int)Math.Round(MicVolume), MicMuted) is { } change)
                await ApplySeirenMiniAsync(change, cancellationToken);
            return;
        }
        if (IsJolie) return;
        if (IsSimpleServiceAudio)
        {
            await WriteSimpleServiceMicrophoneAsync(cancellationToken);
            return;
        }
        var (previousMuted, previousVolume) = ConfirmedAudioValue(
            HeadsetAudioSetting.Microphone, (MicMuted, MicVolume));
        var writesVolume = IsFeature91 ||
            (IsProtocol25 && RazerProtocol25FeatureProtocol.SupportsHidMicVolume(_connection.ProductId)) ||
            _connection.Transport == RazerHeadsetAudioTransport.CamyT1;
        var applied = _connection.Transport switch
        {
            RazerHeadsetAudioTransport.Mxic64 or RazerHeadsetAudioTransport.ValkyrieT3Feature64 or RazerHeadsetAudioTransport.Jolie64 =>
                await RunMxicWriteAsync((service, token) => service.SetMicMuteAsync(MicMuted, token), cancellationToken),
            RazerHeadsetAudioTransport.Valkyrie64 or RazerHeadsetAudioTransport.Billie64 =>
                await RunValkyrieWriteAsync((service, token) => service.SetMicMuteAsync(MicMuted, token), cancellationToken),
            // Native GIP: the eight identities either have no mute command or expose
            // it only through a devIndex/type tuple this card does not model.
            RazerHeadsetAudioTransport.Gip60 => false,
            RazerHeadsetAudioTransport.Protocol25Feature65 =>
                await RunWriteAsync(async (service, token) =>
                {
                    await service.SetMicMuteAsync(MicMuted, token);
                    if (writesVolume)
                    {
                        try
                        {
                            await service.SetMicVolumeAsync((byte)Math.Round(MicVolume), token);
                        }
                        catch
                        {
                            await service.SetMicMuteAsync(previousMuted, CancellationToken.None);
                            throw;
                        }
                    }
                }, cancellationToken),
            _ => await RunWriteAsync(async (service, token) =>
                {
                    await service.SetMicMuteAsync(MicMuted, token);
                    await service.SetMicVolumeAsync((byte)Math.Round(MicVolume), token);
                }, cancellationToken),
        };
        if (!applied) return;

        await SaveHeadsetSettingAsync(
            settings =>
            {
                if (writesVolume)
                {
                    settings.MicrophoneVolumePercent = (int)Math.Round(MicVolume);
                }
                settings.MicrophoneMute = MicMuted;
            },
            settings =>
            {
                if (writesVolume)
                {
                    settings.MicrophoneVolumePercent = (int)Math.Round(previousVolume);
                }
                settings.MicrophoneMute = previousMuted;
            },
            () =>
            {
                MicMuted = previousMuted;
                MicVolume = previousVolume;
            },
            async token =>
            {
                if (IsFeature91)
                {
                    var service = OpenService();
                    await service.SetMicMuteAsync(previousMuted, token);
                    await service.SetMicVolumeAsync((byte)Math.Round(previousVolume), token);
                }
                else if (IsProtocol25)
                {
                    var service = OpenService();
                    await service.SetMicMuteAsync(previousMuted, token);
                    if (writesVolume)
                    {
                        await service.SetMicVolumeAsync((byte)Math.Round(previousVolume), token);
                    }
                }
                else if (IsMxic && !IsGip)
                {
                    await using var service = OpenMxicService();
                    await service.SetMicMuteAsync(previousMuted, token);
                }
                else if (IsGip)
                {
                    // The card exposes no microphone mute for native GIP headsets.
                }
                else
                {
                    await using var service = OpenValkyrieService();
                    await service.SetMicMuteAsync(previousMuted, token);
                }
            },
            cancellationToken);
    }

    [ProfileSetting("headset.source", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplySourceAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Source, SelectedSourceIndex);
        if (!await RunWriteAsync(
                (service, token) => service.SetAudioSourceAsync(Sources[SelectedSourceIndex], token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => settings.AudioSourceIndex = SelectedSourceIndex,
            settings => settings.AudioSourceIndex = previous,
            () => SelectedSourceIndex = previous,
            token => OpenService().SetAudioSourceAsync(Sources[previous], token),
            cancellationToken);
    }

    [ProfileSetting("headset.parametric-eq", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyParametricEqAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.ParametricEq, CurrentParametricEq());
        if (!await RunWriteAsync(
                (service, token) => service.SetParametricEqAsync(CurrentParametricEq(), token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => CopyParametricEq(settings, CurrentParametricEq()),
            settings => CopyParametricEq(settings, previous),
            () => RestoreParametricEq(previous),
            token => OpenService().SetParametricEqAsync(previous, token),
            cancellationToken);
    }

    [ProfileSetting("headset.mic-compressor", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicCompressorAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Compressor, CurrentMicCompressor());
        if (!await RunWriteAsync(
                (service, token) => service.SetMicCompressorAsync(CurrentMicCompressor(), token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => CopyMicCompressor(settings, CurrentMicCompressor()),
            settings => CopyMicCompressor(settings, previous),
            () => RestoreMicCompressor(previous),
            token => OpenService().SetMicCompressorAsync(previous, token),
            cancellationToken);
    }

    [ProfileSetting("headset.haptics", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyHapticsAsync(CancellationToken cancellationToken = default) =>
        IsNxp
            ? SaveNxpHapticsAsync(cancellationToken)
            : IsAvnera65
            ? SaveAvneraHapticsAsync(cancellationToken)
            : IsKrakenHaptics
            ? SaveKrakenHapticsAsync(cancellationToken)
            : IsBillieHaptics
            ? SaveBillieHapticsAsync(cancellationToken)
            : !IsFeature91
            ? Task.CompletedTask
            : RunWriteAsync(
                (service, token) => service.SetHapticsAsync(
                    HapticsEnabled, (ushort)Math.Round(HapticsStrength), token),
                cancellationToken);

    private async Task SaveAvneraHapticsAsync(CancellationToken cancellationToken)
    {
        var enabled = HapticsEnabled;
        var strength = (ushort)Math.Round(HapticsStrength);
        (bool Enabled, double Strength) previous = ConfirmedAudioValue(
            HeadsetAudioSetting.Haptics, (enabled, HapticsStrength));
        if (!await RunAvneraWriteAsync(
                (service, token) => service.SetHapticsAsync(enabled, strength, token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => { settings.HapticsEnabled = enabled; settings.HapticsStrength = strength; },
            settings => { settings.HapticsEnabled = previous.Enabled; settings.HapticsStrength = (ushort)Math.Round(previous.Strength); },
            () => { HapticsEnabled = previous.Enabled; HapticsStrength = previous.Strength; },
            async token =>
            {
                await using var service = OpenAvneraService();
                await service.SetHapticsAsync(previous.Enabled, (ushort)Math.Round(previous.Strength), token);
            }, cancellationToken);
    }

    private async Task SaveKrakenHapticsAsync(CancellationToken cancellationToken)
    {
        var enabled = HapticsEnabled;
        var strength = (ushort)Math.Round(HapticsStrength);
        (bool Enabled, double Strength) previous = ConfirmedAudioValue(
            HeadsetAudioSetting.Haptics, (enabled, HapticsStrength));
        if (!await RunWriteAsync(
                (service, token) => service.SetHapticsAsync(enabled, strength, token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => { settings.HapticsEnabled = enabled; settings.HapticsStrength = strength; },
            settings => { settings.HapticsEnabled = previous.Enabled; settings.HapticsStrength = (ushort)Math.Round(previous.Strength); },
            () => { HapticsEnabled = previous.Enabled; HapticsStrength = previous.Strength; },
            token => OpenService().SetHapticsAsync(
                previous.Enabled, (ushort)Math.Round(previous.Strength), token),
            cancellationToken);
    }

    [ProfileSetting("headset.advanced", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyAdvancedAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsTouchControls)
        {
            await WriteProtocol40DndAndGestureAsync(cancellationToken);
            return;
        }
        if (IsNxp)
        {
            await SaveNxpAutoPauseAsync(cancellationToken);
            return;
        }

        if (IsAvnera65)
        {
            await SaveAvneraAutoPauseAsync(cancellationToken);
            return;
        }

        if (!IsFeature91)
        {
            if (!IsMxicDnd) return;
            // MXIC headsets only carry DND, and the composite must still save once.
            var mxicPrevious = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
                (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts)).Dnd;
            if (!await RunMxicWriteAsync(
                    (service, token) => service.SetAudioDndAsync(Dnd, token), cancellationToken))
            {
                return;
            }

            await SaveSettingAsync(mxicPrevious, Dnd, value => Dnd = value,
                (settings, value) => settings.Dnd = value,
                token => RestoreMxicDndAsync(mxicPrevious, token), cancellationToken);
            return;
        }
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
        if (!await RunWriteAsync(
                (service, token) => WriteAdvancedAsync(
                    service, Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts, token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => CopyAdvanced(settings, (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts)),
            settings => CopyAdvanced(settings, previous),
            () =>
            {
                Dnd = previous.Dnd;
                AutoPause = previous.AutoPause;
                GestureControl = previous.GestureControl;
                Dolby = previous.Dolby;
                NightMode = previous.NightMode;
                VoicePrompts = previous.VoicePrompts;
            },
            token => WriteAdvancedAsync(
                OpenService(),
                previous.Dnd, previous.AutoPause, previous.GestureControl,
                previous.Dolby, previous.NightMode, previous.VoicePrompts,
                token),
            cancellationToken);
    }

    [ProfileSetting("headset.mic-processing", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicProcessingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.MicProcessing,
            (MicDeEsser, MicLimiterDb, SelectedMicReverbIndex, MicReverbIntensity));
        if (!await RunWriteAsync(
                (service, token) => WriteMicProcessingAsync(
                    service, MicDeEsser, MicLimiterDb,
                    SelectedMicReverbIndex, MicReverbIntensity, token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => CopyMicProcessing(
                settings, (MicDeEsser, MicLimiterDb, SelectedMicReverbIndex, MicReverbIntensity)),
            settings => CopyMicProcessing(settings, previous),
            () =>
            {
                MicDeEsser = previous.MicDeEsser;
                MicLimiterDb = previous.MicLimiterDb;
                SelectedMicReverbIndex = previous.SelectedMicReverbIndex;
                MicReverbIntensity = previous.MicReverbIntensity;
            },
            token => WriteMicProcessingAsync(
                OpenService(),
                previous.MicDeEsser, previous.MicLimiterDb,
                previous.SelectedMicReverbIndex, previous.MicReverbIntensity,
                token),
            cancellationToken);
    }

    [ProfileSetting("headset.dnd", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyDndAsync(CancellationToken cancellationToken = default)
    {
        if (IsMxicDnd)
        {
            await WriteMxicDndAsync(cancellationToken);
            return;
        }

        if (!IsFeature91) return;
        var previous = Dnd;
        if (!await RunWriteAsync((service, token) => service.SetAudioDndAsync(Dnd, token), cancellationToken)) return;
        await SaveSettingAsync(previous, Dnd, value => Dnd = value, (settings, value) => settings.Dnd = value,
            token => OpenService().SetAudioDndAsync(previous, token), cancellationToken);
    }

    [ProfileSetting("headset.auto-pause", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyAutoPauseAsync(CancellationToken cancellationToken = default)
    {
        if (IsNxp)
        {
            await SaveNxpAutoPauseAsync(cancellationToken);
            return;
        }

        if (IsAvnera65)
        {
            await SaveAvneraAutoPauseAsync(cancellationToken);
            return;
        }

        if (!IsFeature91) return;
        var previous = AutoPause;
        if (!await RunWriteAsync((service, token) => service.SetAudioAutoPauseAsync(AutoPause, token), cancellationToken)) return;
        await SaveSettingAsync(previous, AutoPause, value => AutoPause = value, (settings, value) => settings.AutoPause = value,
            token => OpenService().SetAudioAutoPauseAsync(previous, token), cancellationToken);
    }

    private async Task SaveAvneraAutoPauseAsync(CancellationToken cancellationToken)
    {
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts)).AutoPause;
        if (!await RunAvneraWriteAsync(
                (service, token) => service.SetAutoPauseAsync(
                    AutoPause, _silenceDetectionPeriod, token),
                cancellationToken))
        {
            return;
        }

        await SaveSettingAsync(
            previous,
            AutoPause,
            value => AutoPause = value,
            (settings, value) => settings.AutoPause = value,
            async token =>
            {
                await using var service = OpenAvneraService();
                await service.SetAutoPauseAsync(previous, _silenceDetectionPeriod, token);
            },
            cancellationToken);
    }

    [ProfileSetting("headset.gesture-control", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyGestureControlAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsTouchControls)
        {
            await WriteProtocol40GestureAsync(cancellationToken);
            return;
        }
        if (!IsFeature91) return;
        var previous = GestureControl;
        if (!await RunWriteAsync((service, token) => service.SetAudioGestureControlAsync(GestureControl, token), cancellationToken)) return;
        await SaveSettingAsync(previous, GestureControl, value => GestureControl = value,
            (settings, value) => settings.GestureControl = value,
            token => OpenService().SetAudioGestureControlAsync(previous, token), cancellationToken);
    }

    [ProfileSetting("headset.dolby", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyDolbyAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = Dolby;
        if (!await RunWriteAsync((service, token) => service.SetDolbyStateAsync(Dolby, token), cancellationToken)) return;
        await SaveSettingAsync(previous, Dolby, value => Dolby = value, (settings, value) => settings.Dolby = value,
            token => OpenService().SetDolbyStateAsync(previous, token), cancellationToken);
    }

    [ProfileSetting("headset.night-mode", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyNightModeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = NightMode;
        if (!await RunWriteAsync((service, token) => service.SetEqNightModeAsync(NightMode, token), cancellationToken)) return;
        await SaveSettingAsync(previous, NightMode, value => NightMode = value, (settings, value) => settings.NightMode = value,
            token => OpenService().SetEqNightModeAsync(previous, token), cancellationToken);
    }

    [ProfileSetting("headset.voice-prompts", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyVoicePromptsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = VoicePrompts;
        if (!await RunWriteAsync((service, token) => service.SetAudioVoicePromptsAsync(VoicePrompts, cancellationToken: token), cancellationToken)) return;
        await SaveSettingAsync(previous, VoicePrompts, value => VoicePrompts = value, (settings, value) => settings.VoicePrompts = value,
            token => OpenService().SetAudioVoicePromptsAsync(previous, cancellationToken: token), cancellationToken);
    }

    [ProfileSetting("headset.mic.de-esser", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicDeEsserAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = MicDeEsser;
        if (!await RunWriteAsync((service, token) => service.SetMicDeEsserAsync((byte)Math.Round(MicDeEsser), token), cancellationToken)) return;
        await SaveSettingAsync(previous, MicDeEsser, value => MicDeEsser = value,
            (settings, value) => settings.MicDeEsser = (int)Math.Round(value),
            token => OpenService().SetMicDeEsserAsync((byte)Math.Round(previous), token), cancellationToken);
    }

    [ProfileSetting("headset.mic.limiter", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicLimiterAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previous = MicLimiterDb;
        if (!await RunWriteAsync((service, token) => service.SetMicLimiterAsync((sbyte)Math.Round(MicLimiterDb), token), cancellationToken)) return;
        await SaveSettingAsync(previous, MicLimiterDb, value => MicLimiterDb = value,
            (settings, value) => settings.MicLimiterDb = (int)Math.Round(value),
            token => OpenService().SetMicLimiterAsync((sbyte)Math.Round(previous), token), cancellationToken);
    }

    [ProfileSetting("headset.mic.reverb", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicReverbAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFeature91) return;
        var previousIndex = SelectedMicReverbIndex;
        var previousIntensity = MicReverbIntensity;
        if (!await RunWriteAsync(
                (service, token) => service.SetMicReverbAsync(
                    MicReverbModes[SelectedMicReverbIndex],
                    (byte)Math.Round(MicReverbIntensity),
                    token),
                cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.MicReverbIndex = SelectedMicReverbIndex;
                settings.MicReverbIntensity = (int)Math.Round(MicReverbIntensity);
            },
            settings =>
            {
                settings.MicReverbIndex = previousIndex;
                settings.MicReverbIntensity = (int)Math.Round(previousIntensity);
            },
            () =>
            {
                SelectedMicReverbIndex = previousIndex;
                MicReverbIntensity = previousIntensity;
            },
            token => OpenService().SetMicReverbAsync(
                MicReverbModes[previousIndex], (byte)Math.Round(previousIntensity), token),
            cancellationToken);
    }

}
