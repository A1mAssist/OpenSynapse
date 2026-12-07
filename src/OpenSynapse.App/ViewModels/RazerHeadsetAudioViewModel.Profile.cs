using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private Func<ProfileDocument>? _getActiveProfile;
    private Func<CancellationToken, Task<bool>>? _saveProfileAsync;

    private string HeadsetProfileKey => $"1532:{_connection.ProductId:X4}";
    private IDeviceProfileApplier? _profileApplier;
    internal Func<string?>? ProfileNameOverride { get; set; }

    private ProfileDocument? CurrentHeadsetProfile()
    {
        var document = _getActiveProfile?.Invoke();
        return document is not null && ProfileNameOverride?.Invoke() is { } name &&
            document.Profiles.ContainsKey(name) && name != document.ActiveProfileName
                ? DeviceProfileSelection.For(document, name) : document;
    }

    internal static DeviceDescriptor CreateProfileDescriptor(RazerHeadsetAudioConnection connection) =>
        new($"1532:{connection.ProductId:X4}", connection.Name, 0x1532, connection.ProductId,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            connection.FeatureReportByteLength, 1, 2, "headset-audio", DeviceCategory.Headset);

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (CurrentHeadsetProfile() is not { } document)
        {
            return;
        }

        if (Mixer053E is { } mixer)
        {
            await mixer.ApplyPersistedProfileAsync(powerSource, cancellationToken);
            return;
        }

        if (Ripsaw is { } ripsaw)
        {
            await ripsaw.ApplyPersistedProfileAsync(powerSource, cancellationToken);
            return;
        }

        if (Lighting is { } lighting &&
            (IsKrakenBase || IsProtocol25 || IsProtocol40 || _connection.ProductId == 0x0574))
        {
            // These headsets put their Chroma on the card merged into this page, not
            // the standard Chroma interface. Replay it here so a reconnect restores
            // the saved effect instead of falling back to the firmware default.
            await lighting.ApplyPersistedProfileAsync(powerSource, cancellationToken);
        }

        var descriptor = CreateProfileDescriptor(_connection);
        var resolved = ProfileResolver.Resolve(document, descriptor, powerSource);
        if (IsSeirenMini)
        {
            await ApplySeirenMiniProfileAsync(resolved.Headset, cancellationToken);
            return;
        }
        if (!IsFeature91)
        {
            // THX is a Windows-side component, so it replays through the applier even
            // when the device settings themselves use a 37/64-byte transport.
            var thxApplier = new HeadsetAudioProfileApplier(_ => _connection, ApplyThxStatus);
            await thxApplier.ApplyAsync(
                new DeviceProfileApplyContext(document, descriptor, powerSource, resolved),
                cancellationToken);
            if (IsCarol)
            {
                ApplyState(await OpenService().ReadStateAsync(cancellationToken));
                return;
            }
            await ApplyPersistedTransportProfileAsync(resolved.Headset, cancellationToken);
            return;
        }

        await ApplyProfileAsync(document, powerSource, cancellationToken);
    }

    [NotProfileScoped]
    internal async Task<ProfileDeviceApplyResult> ApplyProfileAsync(
        ProfileDocument document,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        var descriptor = CreateProfileDescriptor(_connection);
        var resolved = ProfileResolver.Resolve(document, descriptor, powerSource);
        var applier = _profileApplier ??= new HeadsetAudioProfileApplier(_ => _connection, ApplyThxStatus);
        var result = await applier.ApplyAsync(
            new DeviceProfileApplyContext(document, descriptor, powerSource, resolved),
            cancellationToken);
        if (IsProductFeature91Audio && result.Items.Any(item =>
                item.Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified))
        {
            ApplyState(await OpenService().ReadStateAsync(cancellationToken));
        }
        return result;
    }

    // The Feature91 applier cannot talk to the 64-byte Mxic/Valkyrie/KrakenBase
    // transports, so those headsets replay the settings their own services write.
    // KrakenBase has no EQ writer and keeps its Chroma on the 37-byte lighting card.
    [NotProfileScoped]
    private async Task ApplyPersistedTransportProfileAsync(
        HeadsetProfileSettings profile,
        CancellationToken cancellationToken)
    {
        // NXP replay is owned by HeadsetAudioProfileApplier; never send generic HID EQ/mute here.
        if (IsNxp || IsCarol) return;
        if (IsGip) { await ApplyPersistedGipProfileAsync(profile, cancellationToken); return; }

        async Task AttemptAsync(string key, Func<CancellationToken, Task> write)
        {
            try
            {
                await write(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"profile {key}: {exception.Message}");
            }
        }

        if (IsJolie)
        {
            await ApplyPersistedJolietEqAsync(profile, cancellationToken);
            await ApplyPersistedJolietLightingAsync(profile, cancellationToken);
            await ApplyPersistedJolietPowerAsync(profile, cancellationToken);
            return;
        }

        if (_connection.ProductId == 0x0548 && profile.SpatialMode is { } spatialMode)
            await AttemptAsync("headset.spatial-mode", token => OpenService().SetSpatialModeAsync((byte)spatialMode, token));

        if (RazerHeadsetEqCatalog.HasPresetBanks(_connection.ProductId))
        {
            await AttemptAsync("headset.eq.banks", token => ApplyPersistedOnboardEqAsync(profile, token));
        }
        else if ((IsGip && profile.EqBandsTenths is { } tenths
                     ? ReadBandLevels(tenths)?.Select(value => value / 10d).ToArray()
                     : ReadBandLevels(profile.EqBands)) is { } levels)
        {
            var bands = levels.Select(level => ToFirmwareBand(level)).ToArray();
            if (IsT3 || IsGip && !RazerGipHeadsetProtocol.SupportsCustomEqPreset(_connection.ProductId))
            {
                await AttemptAsync("headset.eq.bands", async token =>
                {
                    await using var service = OpenMxicService();
                    await service.SetEqBandsAsync(bands, token);
                });
            }
            else if (!IsKrakenBase)
            {
                var customIndex = Array.FindIndex(ActivePresets, item => item.Key == "RazerHeadsetPresetCustom");
                if (customIndex >= 0)
                {
                    var customPreset = ActivePresets[customIndex].Value;
                    await AttemptAsync(
                        "headset.eq.bands",
                        token => WriteCustomEqHardwareAsync(customPreset, bands, token));
                }
            }
        }

        // A custom-band write also selects the Custom preset, so the stored preset has
        // to go last to reproduce whichever selection the user made last.
        if (!IsKrakenBase && (!IsGip || RazerGipHeadsetProtocol.SupportsEqPreset(_connection.ProductId)) &&
            TryParseHexByte(profile.EqPreset) is { } preset)
        {
            await AttemptAsync("headset.eq.preset", token => WriteEqPresetHardwareAsync(preset, token));
        }

        if (IsValkyrie && ReadBandLevels(profile.MicEqBands) is { } micLevels)
        {
            var bands = micLevels.Select(level => ToFirmwareBand(level)).ToArray();
            await AttemptAsync("headset.mic.eq-bands", async token =>
            {
                await using var service = OpenValkyrieService();
                await service.SetMicBandsAsync(bands, token);
            });
        }

        if (profile.MicrophoneMute is { } muted)
        {
            await AttemptAsync("headset.microphone", token => WriteMicMuteAsync(muted, token));
        }

        if (profile.MicMonitoringEnabled is { } monitoring &&
            (IsMxicSidetone || IsValkyrieSidetone || IsAvnera65))
        {
            await AttemptAsync("headset.mic-monitoring", async token =>
            {
                if (IsMxicSidetone)
                {
                    await using var service = OpenMxicService();
                    await service.SetSidetoneAsync(monitoring, token);
                }
                else if (IsValkyrieSidetone)
                {
                    await using var service = OpenValkyrieService();
                    await service.SetSidetoneAsync(monitoring, token);
                }
                else
                {
                    await using var service = OpenAvneraService();
                    await service.SetSidetoneAsync(
                        monitoring ? (byte)Math.Max(1, (int)_sidetonePercent) : (byte)0,
                        token);
                }
            });
        }

        if (IsMxicAnc || IsValkyrieAnc)
        {
            RazerAncState? requestedAnc = profile.AncModeIndex is int configuredAncIndex &&
                configuredAncIndex >= 0 && configuredAncIndex < DeviceAncStates.Length
                    ? DeviceAncStates[configuredAncIndex]
                    : profile.AncEnabled is bool ancEnabled
                        ? ancEnabled ? RazerAncState.On : RazerAncState.Off
                        : null;
            if (requestedAnc is { } anc)
            {
                var level = (byte)Math.Clamp(profile.AncLevel ?? 0, 0, 10);
                await AttemptAsync("headset.anc", async token =>
                {
                    if (IsMxicAnc)
                    {
                        await using var service = OpenMxicService();
                        await service.SetAncAsync(anc, level, token);
                    }
                    else
                    {
                        await using var service = OpenValkyrieService();
                        await service.SetAncAsync(anc, level, token);
                    }
                });
            }
        }

    }

    private async Task WriteMicMuteAsync(bool muted, CancellationToken cancellationToken)
    {
        switch (_connection.Transport)
        {
            case RazerHeadsetAudioTransport.Mxic64:
            case RazerHeadsetAudioTransport.ValkyrieT3Feature64:
            case RazerHeadsetAudioTransport.Jolie64:
                await using (var service = OpenMxicService())
                {
                    await service.SetMicMuteAsync(muted, cancellationToken);
                }
                break;
            case RazerHeadsetAudioTransport.Valkyrie64:
            case RazerHeadsetAudioTransport.Billie64:
                await using (var service = OpenValkyrieService())
                {
                    await service.SetMicMuteAsync(muted, cancellationToken);
                }
                break;
            default:
                await OpenService().SetMicMuteAsync(muted, cancellationToken);
                break;
        }
    }

    private static byte? TryParseHexByte(string? value) =>
        byte.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static double[]? ReadBandLevels(IReadOnlyDictionary<string, int>? source)
    {
        if (source is not { Count: 5 or 8 or 10 })
        {
            return null;
        }

        var levels = new double[source.Count];
        for (var index = 0; index < levels.Length; index++)
        {
            if (!source.TryGetValue(index.ToString(CultureInfo.InvariantCulture), out var level))
            {
                return null;
            }
            levels[index] = level;
        }
        return levels;
    }

    private static Dictionary<string, int> ToBandMap(IEnumerable<double> levels) =>
        levels
            .Select((level, index) => (Key: index.ToString(), Value: (int)Math.Round(level)))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, double> ToThxBandMap(IEnumerable<double> levels) =>
        levels.Select((level, index) => (Key: index.ToString(CultureInfo.InvariantCulture), Value: level))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);

    private async Task WriteEqPresetHardwareAsync(byte preset, CancellationToken cancellationToken)
    {
#if DEBUG
        if (_onboardEqQaSelect is { } preview) { await preview(preset, cancellationToken); return; }
#endif
        switch (_connection.Transport)
        {
            case RazerHeadsetAudioTransport.Mxic64:
            case RazerHeadsetAudioTransport.ValkyrieT3Feature64:
            case RazerHeadsetAudioTransport.Jolie64:
            case RazerHeadsetAudioTransport.Gip60:
                await using (var service = OpenMxicService())
                {
                    await service.SetEqPresetAsync(preset, cancellationToken);
                }
                break;
            case RazerHeadsetAudioTransport.Valkyrie64:
            case RazerHeadsetAudioTransport.Billie64:
                await using (var service = OpenValkyrieService())
                {
                    await service.SetEqPresetAsync(preset, cancellationToken);
                }
                break;
            default:
                await OpenService().SetEqPresetAsync(preset, cancellationToken);
                break;
        }
    }

    private async Task WriteCustomEqHardwareAsync(
        byte preset,
        IReadOnlyList<byte> bands,
        CancellationToken cancellationToken)
    {
        switch (_connection.Transport)
        {
            case RazerHeadsetAudioTransport.Mxic64:
            case RazerHeadsetAudioTransport.ValkyrieT3Feature64:
            case RazerHeadsetAudioTransport.Jolie64:
            case RazerHeadsetAudioTransport.Gip60:
                await using (var service = OpenMxicService())
                {
                    await service.SetCustomEqAsync(preset, bands, cancellationToken);
                }
                break;
            case RazerHeadsetAudioTransport.Valkyrie64:
            case RazerHeadsetAudioTransport.Billie64:
                await using (var service = OpenValkyrieService())
                {
                    await service.SetCustomEqAsync(preset, bands, cancellationToken);
                }
                break;
            default:
                await OpenService().SetCustomEqAsync(preset, bands, cancellationToken);
                break;
        }
    }

    private async Task WriteChromaEffectHardwareAsync(
        RazerChromaEffect effect,
        Color primary,
        Color secondary,
        int directionIndex,
        CancellationToken cancellationToken)
    {
        if (IsAvnera65)
        {
            await using var service = OpenAvneraService();
            await service.SetChromaEffectAsync(
                effect, primary.R, primary.G, primary.B, cancellationToken);
            return;
        }

        if (IsJolie && IsSoftwareRenderedEffect(effect))
        {
            // The Joliet firmware has no Starlight/Fire/Audio Meter id; these run
            // as 25 fps per-LED frames on the same custom-frame channel as Ambient.
            await StartSoftwareEffectCoreAsync(effect, primary, secondary, directionIndex, cancellationToken);
            return;
        }

        await StopSoftwareEffectCoreAsync(fadeOut: true);
        await WriteChromaEffectAsync(
            OpenChromaService(), effect, primary, secondary, cancellationToken);
    }

    private async Task WriteChromaBrightnessHardwareAsync(
        double brightness,
        CancellationToken cancellationToken)
    {
        if (IsAvnera65)
        {
            await using var service = OpenAvneraService();
            await service.SetChromaBrightnessAsync((byte)Math.Round(brightness), cancellationToken);
            return;
        }

        await OpenChromaService().SetBrightnessAsync((byte)Math.Round(brightness), cancellationToken);
    }

    private RazerParametricEqBand CurrentParametricEq() =>
        new(
            _parametricEqProfile,
            _parametricEqDirection,
            (byte)ParametricEqBandIndex,
            ParametricEqEnabled ? (byte)1 : (byte)0,
            (ushort)Math.Round(ParametricEqFrequency),
            (sbyte)Math.Round(ParametricEqGain),
            (byte)Math.Round(ParametricEqQ),
            _parametricEqFilterType);

    private void RestoreParametricEq(RazerParametricEqBand band)
    {
        _parametricEqProfile = band.Profile;
        _parametricEqDirection = band.Direction;
        _parametricEqFilterType = band.FilterType;
        ParametricEqEnabled = band.Enabled;
        ParametricEqBandIndex = band.Index;
        ParametricEqFrequency = band.Frequency;
        ParametricEqGain = band.GainTenths;
        ParametricEqQ = band.QFactorTenths;
    }

    private static void CopyParametricEq(HeadsetProfileSettings settings, RazerParametricEqBand band)
    {
        settings.ParametricEqEnabled = band.Enabled;
        settings.ParametricEqBandIndex = band.Index;
        settings.ParametricEqFrequency = band.Frequency;
        settings.ParametricEqGain = band.GainTenths;
        settings.ParametricEqQ = band.QFactorTenths;
        settings.ParametricEqProfile = band.Profile;
        settings.ParametricEqDirection = band.Direction;
        settings.ParametricEqFilterType = band.FilterType;
    }

    private RazerMicCompressor CurrentMicCompressor() =>
        new(
            _micCompressorProfile,
            MicCompressorEnabled ? (byte)1 : (byte)0,
            (sbyte)Math.Round(MicCompressorDb),
            (ushort)Math.Round(MicCompressorRatio),
            (ushort)Math.Round(MicCompressorAttack),
            (ushort)Math.Round(MicCompressorRelease));

    private void RestoreMicCompressor(RazerMicCompressor compressor)
    {
        _micCompressorProfile = compressor.Profile;
        MicCompressorEnabled = compressor.Enabled;
        MicCompressorDb = compressor.Db;
        MicCompressorRatio = compressor.RatioTenths;
        MicCompressorAttack = compressor.AttackTime;
        MicCompressorRelease = compressor.ReleaseTime;
    }

    private static void CopyMicCompressor(HeadsetProfileSettings settings, RazerMicCompressor compressor)
    {
        settings.MicCompressorEnabled = compressor.Enabled;
        settings.MicCompressorProfile = compressor.Profile;
        settings.MicCompressorDb = compressor.Db;
        settings.MicCompressorRatio = compressor.RatioTenths;
        settings.MicCompressorAttack = compressor.AttackTime;
        settings.MicCompressorRelease = compressor.ReleaseTime;
    }

    private async Task WriteAdvancedAsync(
        RazerHeadsetAudioService service,
        bool dnd,
        bool autoPause,
        bool gestureControl,
        bool dolby,
        bool nightMode,
        bool voicePrompts,
        CancellationToken cancellationToken)
    {
        if (_hasDnd) await service.SetAudioDndAsync(dnd, cancellationToken);
        if (_hasAutoPause) await service.SetAudioAutoPauseAsync(autoPause, cancellationToken);
        if (_hasGestureControl) await service.SetAudioGestureControlAsync(gestureControl, cancellationToken);
        if (_hasDolby) await service.SetDolbyStateAsync(dolby, cancellationToken);
        if (_hasNightMode) await service.SetEqNightModeAsync(nightMode, cancellationToken);
        if (_hasVoicePrompts) await service.SetAudioVoicePromptsAsync(voicePrompts, cancellationToken: cancellationToken);
    }

    private void CopyAdvanced(
        HeadsetProfileSettings settings,
        (bool Dnd, bool AutoPause, bool GestureControl, bool Dolby, bool NightMode, bool VoicePrompts) values)
    {
        if (_hasDnd) settings.Dnd = values.Dnd;
        if (_hasAutoPause) settings.AutoPause = values.AutoPause;
        if (_hasGestureControl) settings.GestureControl = values.GestureControl;
        if (_hasDolby) settings.Dolby = values.Dolby;
        if (_hasNightMode) settings.NightMode = values.NightMode;
        if (_hasVoicePrompts) settings.VoicePrompts = values.VoicePrompts;
    }

    private async Task WriteMicProcessingAsync(
        RazerHeadsetAudioService service,
        double deEsser,
        double limiterDb,
        int reverbIndex,
        double reverbIntensity,
        CancellationToken cancellationToken)
    {
        if (_hasMicDeEsser) await service.SetMicDeEsserAsync((byte)Math.Round(deEsser), cancellationToken);
        if (_hasMicLimiter) await service.SetMicLimiterAsync((sbyte)Math.Round(limiterDb), cancellationToken);
        if (_hasMicReverb)
        {
            await service.SetMicReverbAsync(
                MicReverbModes[reverbIndex], (byte)Math.Round(reverbIntensity), cancellationToken);
        }
    }

    private void CopyMicProcessing(
        HeadsetProfileSettings settings,
        (double MicDeEsser, double MicLimiterDb, int SelectedMicReverbIndex, double MicReverbIntensity) values)
    {
        if (_hasMicDeEsser) settings.MicDeEsser = (int)Math.Round(values.MicDeEsser);
        if (_hasMicLimiter) settings.MicLimiterDb = (int)Math.Round(values.MicLimiterDb);
        if (_hasMicReverb)
        {
            settings.MicReverbIndex = values.SelectedMicReverbIndex;
            settings.MicReverbIntensity = (int)Math.Round(values.MicReverbIntensity);
        }
    }

    private HeadsetProfileSettings? ResolveHeadsetProfileSettings()
    {
        if (_getActiveProfile is null)
        {
            return null;
        }

        var active = CurrentHeadsetProfile()!;
        if (!active.Devices.TryGetValue(HeadsetProfileKey, out var settings))
        {
            settings = new DeviceProfileSettings();
            active.Devices[HeadsetProfileKey] = settings;
        }

        return settings.Headset;
    }

    private Task<bool> SaveSettingAsync<T>(
        T previous,
        T current,
        Action<T> revertUi,
        Action<HeadsetProfileSettings, T> edit,
        Func<CancellationToken, Task>? revertHardware,
        CancellationToken cancellationToken) =>
        SaveHeadsetSettingAsync(
            settings => edit(settings, current),
            settings => edit(settings, previous),
            () => revertUi(previous),
            revertHardware,
            cancellationToken);

    private async Task<bool> SaveHeadsetSettingAsync(
        Action<HeadsetProfileSettings> edit,
        Action<HeadsetProfileSettings> revert,
        Action? revertUi,
        Func<CancellationToken, Task>? revertHardware,
        CancellationToken cancellationToken)
    {
        var contextChanged = _audioAutoApplyContextCurrent?.Invoke() == false;
        var settings = contextChanged || _getActiveProfile is null || _saveProfileAsync is null
            ? null : ResolveHeadsetProfileSettings();
        if (!contextChanged && settings is null)
        {
            return true;
        }

        Exception? failure = contextChanged ? new OperationCanceledException() : null;
        try
        {
            if (!contextChanged)
            {
                edit(settings!);
                if (!await _saveProfileAsync!(cancellationToken))
                    failure = new IOException("The headset profile could not be saved.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            failure = new OperationCanceledException(cancellationToken);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (failure is null)
        {
            return true;
        }

        if (settings is not null) revert(settings);
        revertUi?.Invoke();
        if (revertHardware is not null)
        {
            try
            {
                await revertHardware(CancellationToken.None);
                _confirmAudioRollback?.Invoke();
            }
            catch
            {
                // The save failure is what the user must see; a failed hardware
                // rollback must not replace it.
            }
        }

        OperationStatusText = string.Empty;
        if (failure is OperationCanceledException)
        {
            throw failure;
        }

        ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
        return false;
    }
}
