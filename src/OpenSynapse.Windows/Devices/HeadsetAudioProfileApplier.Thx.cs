using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class HeadsetAudioProfileApplier
{
    private async Task ApplyThxAsync(
        RazerHeadsetAudioConnection connection,
        HeadsetProfileSettings profile,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        if (profile.ThxSpatialEnabled is null &&
            profile.ThxEqualizerEnabled is null &&
            profile.ThxPreset is null &&
            profile.ThxBands is null &&
            profile.ThxNormalizationEnabled is null &&
            profile.ThxVoiceClarityEnabled is null &&
            profile.ThxBassBoostEnabled is null &&
            profile.ThxSidetoneEnabled is null &&
            profile.ThxCaptureNormalizationEnabled is null &&
            profile.ThxCaptureVocalClarityEnabled is null &&
            profile.ThxCaptureNoiseReductionEnabled is null &&
            profile.ThxCaptureVoiceGateEnabled is null)
        {
            return;
        }

        await using var controller = new WindowsThxHeadsetController(
            connection.ProductId, connection.ContainerId);
        ThxAudioState? state;
        try
        {
            var status = await controller.ReadAsync(ThxAudioEndpoint.Headphones, cancellationToken);
            state = status.State;
            if (state is null)
            {
                results.Add(new ProfileSettingApplyResult(
                    "headset.thx", ProfileSettingApplyStatus.Skipped, status.Error ?? "THX state is unavailable."));
                _thxReadback?.Invoke(status);
                return;
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            results.Add(new ProfileSettingApplyResult(
                "headset.thx", ProfileSettingApplyStatus.Skipped, exception.Message));
            return;
        }

        // Changing routes or presets can change the enhancement values returned by THX.
        void AcceptReadback(ThxAudioStatus status)
        {
            state = status.State ?? state;
            EnsureThxApplied(status);
        }

        if (profile.ThxSpatialEnabled is { } spatial && spatial != state.SpatialEnabled)
        {
            await ApplyAsync(
                "headset.thx.spatial",
                async token =>
                {
                    var status = await ApplySpatialWithOdessaFirmwareEqAsync(
                        controller, connection, spatial, _diagnostic, token);
                    AcceptReadback(status);
                },
                results,
                cancellationToken);
        }
        else if (profile.ThxSpatialEnabled is not null)
        {
            results.Add(Skipped("headset.thx.spatial"));
        }

        if (profile.ThxEqualizerEnabled is { } equalizer && equalizer != state.EqualizerEnabled)
        {
            await ApplyAsync(
                "headset.thx.equalizer",
                async token =>
                {
                    var status = await controller.SetEqualizerAsync(
                        ThxAudioEndpoint.Headphones, equalizer, token);
                    AcceptReadback(status);
                },
                results,
                cancellationToken);
        }
        else if (profile.ThxEqualizerEnabled is not null)
        {
            results.Add(Skipped("headset.thx.equalizer"));
        }

        var desiredBands = ResolveThxBands(profile);
        var bandsWithPreset = false;
        if (profile.ThxPreset is { Length: > 0 } preset &&
            !StringComparer.Ordinal.Equals(preset, state.SelectedPresetId))
        {
            var bands = desiredBands;
            _diagnostic?.Invoke(
                $"thx replay preset={preset} previous={state.SelectedPresetId ?? "-"} " +
                $"bands={(bands is null ? "none" : "saved")}");
            await ApplyAsync(
                "headset.thx.preset",
                async token =>
                {
                    var status = bands is null
                        ? await controller.SelectPresetOnlyAsync(
                            ThxAudioEndpoint.Headphones, preset, token)
                        : await controller.SelectPresetAsync(
                            ThxAudioEndpoint.Headphones, preset, bands, token);
                    AcceptReadback(status);
                },
                results,
                cancellationToken);
            bandsWithPreset = bands is not null;
        }
        else if (profile.ThxPreset is not null)
        {
            results.Add(Skipped("headset.thx.preset"));
        }

        if (desiredBands is not null)
        {
            if (bandsWithPreset)
            {
                // The preset write above already carried this preset's saved curve.
                results.Add(Skipped("headset.thx.bands"));
            }
            else if (!desiredBands.SequenceEqual(state.EqualizerBands.Select(band => band.GainDb)))
            {
                _diagnostic?.Invoke(
                    $"thx replay gains bands={desiredBands.Length} preset={state.SelectedPresetId ?? "-"}");
                await ApplyAsync(
                    "headset.thx.bands",
                    async token =>
                    {
                        var status = await controller.SetGainsAsync(
                            ThxAudioEndpoint.Headphones, desiredBands, token);
                        AcceptReadback(status);
                    },
                    results,
                    cancellationToken);
            }
            else
            {
                results.Add(Skipped("headset.thx.bands"));
            }
        }

        await ApplyThxEnhancementAsync(
            controller, state.SoundNormalization, "headset.thx.normalization",
            ThxAudioEnhancementKind.SoundNormalization,
            profile.ThxNormalizationEnabled, profile.ThxNormalizationLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.VoiceClarity, "headset.thx.voice-clarity",
            ThxAudioEnhancementKind.VoiceClarity,
            profile.ThxVoiceClarityEnabled, profile.ThxVoiceClarityLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.BassBoost, "headset.thx.bass-boost",
            ThxAudioEnhancementKind.BassBoost,
            profile.ThxBassBoostEnabled, profile.ThxBassBoostLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.Sidetone, "headset.thx.sidetone",
            ThxAudioEnhancementKind.Sidetone,
            profile.ThxSidetoneEnabled, profile.ThxSidetoneLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.CaptureNormalization, "headset.thx.capture-normalization",
            ThxAudioEnhancementKind.CaptureNormalization,
            profile.ThxCaptureNormalizationEnabled, profile.ThxCaptureNormalizationLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.CaptureVocalClarity, "headset.thx.capture-vocal-clarity",
            ThxAudioEnhancementKind.CaptureVocalClarity,
            profile.ThxCaptureVocalClarityEnabled, profile.ThxCaptureVocalClarityLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.CaptureNoiseReduction, "headset.thx.capture-noise-reduction",
            ThxAudioEnhancementKind.CaptureNoiseReduction,
            profile.ThxCaptureNoiseReductionEnabled, profile.ThxCaptureNoiseReductionLevel,
            results, cancellationToken);
        await ApplyThxEnhancementAsync(
            controller, state.CaptureVoiceGate, "headset.thx.capture-voice-gate",
            ThxAudioEnhancementKind.CaptureVoiceGate,
            profile.ThxCaptureVoiceGateEnabled, profile.ThxCaptureVoiceGateLevel,
            results, cancellationToken);

        if (FirmwareEqSwitch(connection, _diagnostic) is { } setFirmwareEq)
        {
            // Keep the firmware EQ switch tied to the live THX spatial route even
            // when the profile did not request a spatial change (or older profiles
            // were saved while both paths were on).
            await ApplyAsync(
                "headset.eq.hardware-switch",
                async token =>
                {
                    var live = await controller.ReadAsync(
                        ThxAudioEndpoint.Headphones, token).ConfigureAwait(false);
                    if (live.State is not { } route)
                        throw new IOException(live.Error ?? "THX state is unavailable.");
                    await setFirmwareEq(!route.SpatialEnabled, token).ConfigureAwait(false);
                },
                results,
                cancellationToken);
        }

        if (_thxReadback is not null)
        {
            // Replay changes more than EQ; publish a full readback from the same controller.
            try
            {
                _thxReadback(await controller.ReadAsync(ThxAudioEndpoint.Headphones, cancellationToken));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                results.Add(new("headset.thx.readback", ProfileSettingApplyStatus.Skipped, exception.Message));
            }
        }
    }

    internal static async Task ApplyThxEnhancementAsync(
        IThxAudioController controller,
        ThxAudioEnhancement? current,
        string key,
        ThxAudioEnhancementKind kind,
        bool? enabled,
        int? level,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        if (enabled is null && level is null)
        {
            return;
        }

        var desiredEnabled = enabled ?? current?.Enabled;
        var desiredLevel = level ?? current?.LevelPercent;
        if (desiredEnabled is null || desiredLevel is null)
        {
            results.Add(new ProfileSettingApplyResult(
                key, ProfileSettingApplyStatus.Skipped, "No current enhancement state."));
            return;
        }

        if (current is not null &&
            current.Enabled == desiredEnabled.Value &&
            (!desiredEnabled.Value || current.LevelPercent == desiredLevel.Value))
        {
            results.Add(Skipped(key));
            return;
        }

        await ApplyAsync(
            key,
            async token =>
            {
                var status = await controller.SetEnhancementAsync(
                    ThxAudioEndpoint.Headphones, kind, desiredEnabled.Value,
                    desiredLevel.Value, token);
                EnsureThxApplied(status);
            },
            results,
            cancellationToken);
    }

    private static void EnsureThxApplied(ThxAudioStatus status)
    {
        if (!status.IsAvailable)
        {
            throw new InvalidOperationException(status.Error ?? "THX rejected the setting.");
        }
    }

    private static Func<bool, CancellationToken, Task>? FirmwareEqSwitch(
        RazerHeadsetAudioConnection connection, Action<string>? diagnostic)
    {
        if (connection.ProductId is not (0x0565 or 0x056E)) return null;
        return async (enabled, token) =>
        {
            await using var service = new RazerValkyrieHeadsetService(connection.ProductId, connection.DevicePath, diagnostic);
            await service.SetHardwareEqEnabledAsync(enabled, token).ConfigureAwait(false);
        };
    }

    internal static Task<ThxAudioStatus> RecoverSpatialAsync(
        WindowsThxHeadsetController controller, RazerHeadsetAudioConnection connection,
        ThxAudioStatus live, bool? desired, Action<string>? diagnostic, CancellationToken token) =>
        RecoverSpatialAsync(live, desired, FirmwareEqSwitch(connection, diagnostic),
            (enabled, ct) => controller.SetSpatialAsync(ThxAudioEndpoint.Headphones, enabled, ct),
            diagnostic, token);

    internal static async Task<ThxAudioStatus> RecoverSpatialAsync(
        ThxAudioStatus live, bool? desired,
        Func<bool, CancellationToken, Task>? setFirmwareEq,
        Func<bool, CancellationToken, Task<ThxAudioStatus>> setSpatial,
        Action<string>? diagnostic, CancellationToken token)
    {
        if (desired is not bool target || live.Availability != ThxAudioAvailability.Available ||
            live.State is not { CanEdit: true } state)
            return live;
        token.ThrowIfCancellationRequested();
        if (state.SpatialEnabled != target)
            return await ApplySpatialRouteAsync(setFirmwareEq, setSpatial, target, diagnostic, token).ConfigureAwait(false);

        // The receiver can retain THX while a power-cycled headset resets its own EQ switch.
        if (setFirmwareEq is not null) await setFirmwareEq(!target, token).ConfigureAwait(false);
        return live;
    }

    internal static Task<ThxAudioStatus> ApplySpatialWithOdessaFirmwareEqAsync(
        WindowsThxHeadsetController controller,
        RazerHeadsetAudioConnection connection,
        bool enabled,
        Action<string>? diagnostic,
        CancellationToken cancellationToken) =>
        ApplySpatialRouteAsync(FirmwareEqSwitch(connection, diagnostic),
            (value, token) => controller.SetSpatialAsync(
                ThxAudioEndpoint.Headphones, value, token),
            enabled, diagnostic, cancellationToken);

    internal static async Task<ThxAudioStatus> ApplySpatialRouteAsync(
        Func<bool, CancellationToken, Task>? setFirmwareEq,
        Func<bool, CancellationToken, Task<ThxAudioStatus>> setSpatial,
        bool enabled,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        if (setFirmwareEq is null) return await setSpatial(enabled, cancellationToken).ConfigureAwait(false);

        async Task RestoreFirmwareAsync(bool value)
        {
            try { await setFirmwareEq(value, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error)
            {
                diagnostic?.Invoke($"Odessa firmware EQ restore failed: {error.Message}");
            }
        }

        async Task RestoreSpatialAsync(bool value)
        {
            try { await setSpatial(value, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error)
            {
                diagnostic?.Invoke($"Odessa THX spatial restore failed: {error.Message}");
            }
        }

        if (enabled)
        {
            // Same order as Razer's ThxV4_Fw_Sync: firmware EQ off before THX render EQ on.
            await setFirmwareEq(false, cancellationToken).ConfigureAwait(false);
            try
            {
                var status = await setSpatial(true, cancellationToken).ConfigureAwait(false);
                if (status.State is null || !status.IsAvailable)
                    await RestoreFirmwareAsync(true).ConfigureAwait(false);
                return status;
            }
            catch
            {
                await RestoreFirmwareAsync(true).ConfigureAwait(false);
                throw;
            }
        }

        // THX render EQ off first, then firmware EQ on.
        var disabled = await setSpatial(false, cancellationToken).ConfigureAwait(false);
        if (disabled.State is null || !disabled.IsAvailable)
            return disabled;
        try
        {
            await setFirmwareEq(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            await RestoreSpatialAsync(true).ConfigureAwait(false);
            if (error is OperationCanceledException) throw;
            throw new IOException($"Firmware EQ route update failed: {error.Message}", error);
        }
        return disabled;
    }

    internal static double[]? ResolveThxBands(HeadsetProfileSettings profile)
    {
        if (profile.ThxPreset is { Length: > 0 } preset)
        {
            if (profile.ThxBandsByPreset is { } map &&
                map.TryGetValue(preset, out var bands) &&
                ReadThxBands(bands) is { } stored)
            {
                return stored;
            }

            // Named presets keep their factory curve unless we saved an edit for them.
            return preset.Equals("Custom", StringComparison.OrdinalIgnoreCase)
                ? ReadThxBands(profile.ThxBands)
                : null;
        }

        return ReadThxBands(profile.ThxBands);
    }

}
