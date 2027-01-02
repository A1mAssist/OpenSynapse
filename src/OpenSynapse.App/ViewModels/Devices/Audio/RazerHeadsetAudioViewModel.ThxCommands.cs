using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    [ProfileSetting("headset.thx.spatial", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyThxSpatialAsync(CancellationToken cancellationToken = default)
    {
        var desired = ThxSpatialEnabled;
        var previous = _thxState?.SpatialEnabled ?? !desired;
        var storedSpatial = ResolveHeadsetProfileSettings()?.ThxSpatialEnabled;
        if (!await RunThxAsync(
                (controller, token) => HeadsetAudioProfileApplier.ApplySpatialWithOdessaFirmwareEqAsync(
                    controller, _connection, desired, _diagnostic, token),
                cancellationToken))
        {
            SetThxSpatialDraft(_thxState?.SpatialEnabled ?? previous);
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => settings.ThxSpatialEnabled = ThxSpatialEnabled,
            settings => settings.ThxSpatialEnabled = storedSpatial,
            () => SetThxSpatialDraft(previous),
            async token => ApplyThxStatus(await HeadsetAudioProfileApplier.ApplySpatialWithOdessaFirmwareEqAsync(
                ThxController, _connection, previous, _diagnostic, token)),
            cancellationToken);
    }

    private void SetThxSpatialDraft(bool value) => ThxSpatialEnabled = value;

    [ProfileSetting("headset.thx.preset", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyThxPresetAsync(CancellationToken cancellationToken = default)
    {
        if (_thxState?.Presets.ElementAtOrDefault(SelectedThxPresetIndex) is not { } preset)
        {
            return;
        }
        var previousThx = _thxState;
        var previousIndex = previousThx.Presets.ToList().FindIndex(item => item.Id == previousThx.SelectedPresetId);
        var previousPreset = previousThx.Presets.ElementAtOrDefault(previousIndex);
        var firmwareTarget = FirmwarePresetForThxPreset(preset);
        var previousFirmwareIndex = ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        var settingsBefore = ResolveHeadsetProfileSettings();
        var storedThxPreset = settingsBefore?.ThxPreset;
        var storedEqPreset = settingsBefore?.EqPreset;
        var storedEqBands = settingsBefore?.EqBands;
        var storedEqBanks = settingsBefore?.EqBandsByPreset;
        RazerHeadsetEqSnapshot? firmwareSnapshot = null;
        byte[]? firmwareBands = null;
        _diagnostic?.Invoke($"thx select preset requested={preset.Id} current={previousThx.SelectedPresetId ?? "-"}");
        if (!await RunThxAsync(
                async (controller, token) =>
                {
                    if (firmwareTarget is not { } target)
                        return await SelectThxPresetAsync(controller, preset.Id, token);

                    var previousFirmware = await ReadValkyrieEqPresetAsync(token);
                    var status = await SelectThxPresetAsync(controller, preset.Id, token);
                    if (status.State is null || !status.IsAvailable)
                        return status;

                    try
                    {
                        if (status.State.EqualizerBands.Count != 10)
                            throw new InvalidDataException("THX equalizer did not return ten bands.");
                        var bands = status.State.EqualizerBands
                            .Select(band => ToFirmwareBand(band.GainDb)).ToArray();
                        firmwareSnapshot = await WriteOnboardEqAsync(target, bands, token);
                        firmwareBands = await ReadValkyrieEqProfileAsync(target, token);
                        return status;
                    }
                    catch (Exception original) when (
                        IsExpectedException(original) || original is OperationCanceledException)
                    {
                        var failures = new List<string>();
                        try
                        {
                            ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, CancellationToken.None));
                        }
                        catch (Exception error) { failures.Add(error.Message); }
                        try
                        {
                            if (firmwareSnapshot is not null)
                                await RestoreOnboardEqSnapshotAsync(
                                    firmwareSnapshot, null, CancellationToken.None);
                            else
                                await WriteEqPresetHardwareAsync(previousFirmware, CancellationToken.None);
                        }
                        catch (Exception error) { failures.Add(error.Message); }
                        if (failures.Count > 0)
                        {
                            throw new InvalidOperationException(
                                $"THX preset sync failed: {original.Message}. Restore failed: {string.Join("; ", failures)}",
                                original);
                        }
                        throw;
                    }
                },
                cancellationToken))
        {
            return;
        }

        if (firmwareTarget is not { } appliedTarget || firmwareBands is null)
        {
            await SaveHeadsetSettingAsync(
                settings => settings.ThxPreset = preset.Id,
                settings => settings.ThxPreset = storedThxPreset,
                () => SelectedThxPresetIndex = previousIndex,
                async token =>
                {
                    if (previousPreset is not null)
                    {
                        ApplyThxStatus(await SelectThxPresetAsync(ThxController, previousPreset.Id, token));
                    }
                },
                cancellationToken);
            return;
        }

        var appliedLevels = firmwareBands.Select(FromFirmwareBand).ToArray();
        var appliedHex = appliedTarget.ToString("X2");
        var appliedIsCustom = appliedTarget ==
            RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, 0);
        var saved = await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.ThxPreset = preset.Id;
                settings.EqPreset = appliedHex;
                settings.EqBandsByPreset = new(
                    settings.EqBandsByPreset ?? [], StringComparer.OrdinalIgnoreCase)
                {
                    [appliedHex] = ToThxBandMap(appliedLevels),
                };
                if (appliedIsCustom) settings.EqBands = ToBandMap(appliedLevels);
            },
            settings =>
            {
                settings.ThxPreset = storedThxPreset;
                settings.EqPreset = storedEqPreset;
                settings.EqBands = storedEqBands;
                settings.EqBandsByPreset = storedEqBanks;
            },
            () =>
            {
                SelectedThxPresetIndex = previousIndex;
                ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, previousFirmwareIndex);
                SelectedEqPresetIndex = previousFirmwareIndex;
            },
            async token =>
            {
                Exception? rollbackFailure = null;
                try
                {
                    ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, token));
                }
                catch (Exception error) { rollbackFailure = error; }
                try
                {
                    await RestoreOnboardEqSnapshotAsync(firmwareSnapshot!, null, token);
                }
                catch (Exception error) { rollbackFailure ??= error; }
                if (rollbackFailure is not null) throw rollbackFailure;
            },
            cancellationToken);
        if (!saved) return;

        ApplyEqualizerReadback(new RazerHeadsetEqualizerState(appliedTarget, firmwareBands));
    }

    [ProfileSetting("headset.thx.bands", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyThxBandsAsync(CancellationToken cancellationToken = default)
    {
        var gains = ThxBands.Select(band => band.Level).ToArray();
        if (_thxState?.SelectedPresetId is not { Length: > 0 } presetId)
        {
            return;
        }

        // THX keeps one live gain set; selecting a named preset reloads its factory
        // curve. Save this preset's edit in the profile and replay it on switch.
        var previousThx = _thxState;
        var previous = previousThx.EqualizerBands.Select(band => band.GainDb).ToArray();
        var thxDisplayName = previousThx.Presets.FirstOrDefault(item => item.Id == presetId)?.DisplayName;
        var firmwareTarget = FirmwarePresetForThxPreset(presetId, thxDisplayName);
        var previousFirmwareIndex = ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        var previousFirmwareLevels = EqBands.Select(band => band.Level).ToArray();
        var settingsBefore = ResolveHeadsetProfileSettings();
        var storedThxPreset = settingsBefore?.ThxPreset;
        var storedThxBands = settingsBefore?.ThxBands;
        var storedThxBanks = settingsBefore?.ThxBandsByPreset;
        var storedEqPreset = settingsBefore?.EqPreset;
        var storedEqBands = settingsBefore?.EqBands;
        var storedEqBanks = settingsBefore?.EqBandsByPreset;
        RazerHeadsetEqSnapshot? firmwareSnapshot = null;
        byte[]? firmwareBands = null;
        if (!await RunThxAsync(
                async (controller, token) =>
                {
                    var status = await controller.SetGainsAsync(
                        ThxAudioEndpoint.Headphones, gains, token);
                    if (status.State is null || !status.IsAvailable || firmwareTarget is not { } target)
                        return status;
                    try
                    {
                        var bands = gains.Select(ToFirmwareBand).ToArray();
                        firmwareSnapshot = await WriteOnboardEqAsync(target, bands, token);
                        firmwareBands = await ReadValkyrieEqProfileAsync(target, token);
                        return status;
                    }
                    catch (Exception original) when (
                        IsExpectedException(original) || original is OperationCanceledException)
                    {
                        var failures = new List<string>();
                        try
                        {
                            ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, CancellationToken.None));
                        }
                        catch (Exception error) { failures.Add(error.Message); }
                        if (firmwareSnapshot is not null)
                        {
                            try
                            {
                                await RestoreOnboardEqSnapshotAsync(
                                    firmwareSnapshot, null, CancellationToken.None);
                            }
                            catch (Exception error) { failures.Add(error.Message); }
                        }
                        if (failures.Count > 0)
                        {
                            throw new InvalidOperationException(
                                $"THX EQ sync failed: {original.Message}. Restore failed: {string.Join("; ", failures)}",
                                original);
                        }
                        throw;
                    }
                },
                cancellationToken))
        {
            return;
        }

        var firmwareLevels = firmwareBands?.Select(FromFirmwareBand).ToArray();
        var firmwareHex = firmwareTarget?.ToString("X2");
        var firmwareIsCustom = firmwareTarget is { } targetPreset &&
            targetPreset == RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, 0);
        var saved = await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.ThxPreset = presetId;
                settings.ThxBands = ToThxBandMap(gains);
                var map = settings.ThxBandsByPreset is null
                    ? new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase)
                    : new(settings.ThxBandsByPreset, StringComparer.OrdinalIgnoreCase);
                map[presetId] = ToThxBandMap(gains);
                settings.ThxBandsByPreset = map;
                if (firmwareHex is not null && firmwareLevels is not null)
                {
                    settings.EqPreset = firmwareHex;
                    settings.EqBandsByPreset = new(
                        settings.EqBandsByPreset ?? [], StringComparer.OrdinalIgnoreCase)
                    {
                        [firmwareHex] = ToThxBandMap(firmwareLevels),
                    };
                    if (firmwareIsCustom) settings.EqBands = ToBandMap(firmwareLevels);
                }
            },
            settings =>
            {
                settings.ThxPreset = storedThxPreset;
                settings.ThxBands = storedThxBands;
                settings.ThxBandsByPreset = storedThxBanks;
                if (firmwareHex is not null && firmwareLevels is not null)
                {
                    settings.EqPreset = storedEqPreset;
                    settings.EqBands = storedEqBands;
                    settings.EqBandsByPreset = storedEqBanks;
                }
            },
            () =>
            {
                for (var index = 0; index < previous.Length && index < ThxBands.Count; index++)
                {
                    ThxBands[index].Level = previous[index];
                }
                if (firmwareLevels is not null)
                {
                    ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, previousFirmwareIndex);
                    SelectedEqPresetIndex = previousFirmwareIndex;
                    for (var index = 0; index < previousFirmwareLevels.Length && index < EqBands.Count; index++)
                    {
                        EqBands[index].Level = previousFirmwareLevels[index];
                    }
                }
            },
            async token =>
            {
                Exception? rollbackFailure = null;
                try
                {
                    ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, token));
                }
                catch (Exception error) { rollbackFailure = error; }
                if (firmwareSnapshot is not null)
                {
                    try { await RestoreOnboardEqSnapshotAsync(firmwareSnapshot, null, token); }
                    catch (Exception error) { rollbackFailure ??= error; }
                }
                if (rollbackFailure is not null) throw rollbackFailure;
            },
            cancellationToken);
        if (!saved) return;
        if (firmwareTarget is { } finalPreset && firmwareBands is not null)
        {
            ApplyEqualizerReadback(new RazerHeadsetEqualizerState(finalPreset, firmwareBands));
        }
    }

    /// <summary>
    /// Fills the band sliders from a Synapse 4 EQ export.
    /// </summary>
    internal bool TryLoadSynapseEq(string json)
    {
        var result = SynapseEqProfile.Read(json, ThxBands.Count);
        if (!result.Success)
        {
            _thxErrorText = result.Error == "bandCount"
                ? AppStrings.FormatText(
                    "RazerHeadsetThxImportBandCount", result.SourceBands, ThxBands.Count)
                : AppStrings.Text("RazerHeadsetThxImportInvalid");
            NotifyThxStatus();
            return false;
        }

        for (var index = 0; index < ThxBands.Count; index++)
        {
            ThxBands[index].Level = result.Gains[index];
        }

        _thxErrorText = string.Empty;
        NotifyThxStatus();
        return true;
    }

    private string? ThxCustomPresetId =>
        _thxState?.Presets
            .FirstOrDefault(preset =>
                preset.Id.Equals("Custom", StringComparison.OrdinalIgnoreCase) ||
                preset.DisplayName.Contains("Custom", StringComparison.OrdinalIgnoreCase))
            ?.Id;

    private Task<ThxAudioStatus> SelectThxPresetAsync(
        WindowsThxHeadsetController controller,
        string presetId,
        CancellationToken cancellationToken) =>
        ReadStoredThxBands(presetId) is { } gains
            ? controller.SelectPresetAsync(
                ThxAudioEndpoint.Headphones, presetId, gains, cancellationToken)
            : controller.SelectPresetOnlyAsync(
                ThxAudioEndpoint.Headphones, presetId, cancellationToken);

    private double[]? ReadStoredThxBands(string presetId) =>
        ResolveHeadsetProfileSettings()?.ThxBandsByPreset?.TryGetValue(presetId, out var bands) == true &&
        bands.Count > 0 ? HeadsetAudioProfileApplier.ReadThxBands(bands) : null;

    private bool SupportsThxRenderEqBridge =>
        ThxRenderEqBridge.SupportsFirmwareSync(_connection.ProductId);

    private async Task<ThxAudioState?> ReadThxRenderEqSnapshotAsync(CancellationToken cancellationToken)
    {
        if (!SupportsThxRenderEqBridge)
        {
            return null;
        }

        var status = await ThxController.ReadAsync(
            ThxAudioEndpoint.Headphones, cancellationToken).ConfigureAwait(true);
        if (status.Availability != ThxAudioAvailability.Available &&
            _thxStatus.Availability != ThxHeadsetAvailability.Available &&
            _thxState is null)
        {
            _diagnostic?.Invoke(
                $"thx render EQ sync skipped availability={status.Availability} " +
                $"error={status.Error ?? "-"}");
            return null;
        }
        return ThxRenderEqBridge.ValidateSnapshot(status);
    }

    private async Task<ThxAudioStatus> ApplyThxRenderEqAsync(
        ThxAudioState previous,
        byte firmwarePreset,
        IReadOnlyList<double> gains,
        CancellationToken cancellationToken)
    {
        _diagnostic?.Invoke(
            $"thx render EQ sync requested={ThxRenderEqBridge.RenderPresetName(firmwarePreset)} " +
            $"firmware=0x{firmwarePreset:X2} current={previous.SelectedPresetId ?? "-"}");
        var status = await ThxRenderEqBridge.ApplyAsync(
            ThxController, previous, firmwarePreset, gains, cancellationToken).ConfigureAwait(true);
        _diagnostic?.Invoke(
            $"thx render EQ sync result availability={status.Availability} " +
            $"preset={status.State?.SelectedPresetId ?? "-"} error={status.Error ?? "-"}");
        return status;
    }

    private async Task<ThxAudioStatus> RestoreThxRenderEqAsync(
        ThxAudioState previous,
        CancellationToken cancellationToken)
    {
        var status = await ThxRenderEqBridge.RestoreAsync(ThxController, previous, cancellationToken)
            .ConfigureAwait(true);
        _diagnostic?.Invoke(
            $"thx render EQ restored preset={status.State?.SelectedPresetId ?? "-"}");
        return status;
    }

    /// <summary>
    /// Synapse 3 ran these headsets with VirtualSurround off and its Game EQ on
    /// the headset firmware. Synapse 4 keeps spatial on for the Kitty and uses a
    /// different Game curve, so restore both halves of the old baseline.
    /// </summary>
    [NotProfileScoped]
    public async Task ApplyS3BaselineAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsS3Baseline(_connection.ProductId) || !CanApplyThx) return;

        SetThxSpatialDraft(false);
        await ApplyThxSpatialAsync(cancellationToken);
        if (!CanApplyThx || ThxSpatialEnabled) return;

        var customPresetId = ThxCustomPresetId ?? "Custom";
        await RunThxAsync(
            (controller, token) => controller.SelectPresetAsync(
                ThxAudioEndpoint.Headphones, customPresetId, FlatThxBands, token),
            cancellationToken);

        // 0549 and the other 91-byte THX headsets expose the ten-band firmware EQ.
        // 0521 (KrakenBase37) has no EQ writer here; its Synapse 3 fix is spatial off.
        if (IsFeature91 && CanApplyThx)
        {
            var customIndex = Array.FindIndex(
                ActivePresets, preset => preset.Key == "RazerHeadsetPresetCustom");
            if (customIndex >= 0)
            {
                var customPreset = ActivePresets[customIndex].Value;
                await RunWriteAsync(
                    (service, token) => service.SetCustomEqAsync(
                        customPreset, Synapse3GameBands, token),
                    cancellationToken);
            }
        }
    }

    private WindowsThxHeadsetController ThxController => Runtime.GetThxController();

    private byte? FirmwarePresetForThxPreset(ThxAudioPreset preset) =>
        FirmwarePresetForThxPreset(preset.Id, preset.DisplayName);

    private byte? FirmwarePresetForThxPreset(string? presetId, string? displayName = null) =>
        SupportsThxRenderEqBridge
            ? ThxRenderEqBridge.FirmwarePresetForRender(presetId, displayName)
            : null;

    private async Task<byte> ReadValkyrieEqPresetAsync(CancellationToken cancellationToken)
    {
        await using var service = OpenValkyrieService();
        var state = await service.ReadEqualizerAsync(0, cancellationToken);
        return state.Preset ?? throw new IOException("EQ preset is unavailable.");
    }

    private async Task<byte[]> ReadValkyrieEqProfileAsync(
        byte expectedPreset, CancellationToken cancellationToken)
    {
        await using var service = OpenValkyrieService();
        var state = await service.ReadEqualizerAsync(10, cancellationToken);
        if (state.Preset != expectedPreset || state.Bands is not { Count: 10 } bands)
            throw new IOException("EQ curve readback did not match the synced preset.");
        return bands.ToArray();
    }

    internal bool SkipThxRecovery => _thxStatus.RebootRequired || _thxStatus.ErrorCode == "ThxNativeMissing";
    internal bool CanAcceptThxRecovery => _disposed == 0 &&
        (_thxState is not { } previous || previous.SpatialEnabled == ThxSpatialEnabled);

    internal void AcceptThxRecovery(ThxAudioStatus status)
    {
        if (_disposed != 0) return;
        if (_thxState is null || status.State is null) ApplyThxStatus(status);
        else AcceptSpatialReadback(status.State);
    }

    internal async Task<bool> RecoverThxAsync(PowerSourceKind power, bool reset, CancellationToken token)
    {
        if (SkipThxRecovery) return true;
        var desired = CurrentHeadsetProfile() is { } document
            ? ProfileResolver.Resolve(document, CreateProfileDescriptor(_connection), power).Headset.ThxSpatialEnabled : null;
        return await Runtime.RecoverThxAsync(desired, reset, token, () => CanAcceptThxRecovery, AcceptThxRecovery);
    }

    internal void AcceptSpatialReadback(ThxAudioState state)
    {
        if (_thxState is not { } old || old.SpatialEnabled == state.SpatialEnabled ||
            old.SpatialEnabled != ThxSpatialEnabled) return;
        _thxState = old with { SpatialEnabled = state.SpatialEnabled };
        ConfirmAudioSetting(HeadsetAudioSetting.ThxSpatial, state.SpatialEnabled);
        SetThxSpatialDraft(state.SpatialEnabled);
    }

    private async Task PollThxAsync(Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (!CanApplyThx || _thxState is not { } current) return;
        var revision = _thxReadback.Begin(ThxDraftPreset, ThxBands.Select(band => band.Level));
        try
        {
            var status = await ThxController.ReadAsync(ThxAudioEndpoint.Headphones, cancellationToken);
            if (!isCurrent() || !CanApplyThx || !ReferenceEquals(current, _thxState) ||
                !status.IsAvailable || status.State is not { } state) return;
            AcceptSpatialReadback(state);
            if (revision is not long id || !_thxReadback.CanApply(id, ThxDraftPreset, ThxBands.Select(band => band.Level)) ||
                state.EqualizerBands.Count != 10 || !state.Presets.Any(preset => preset.Id == state.SelectedPresetId) ||
                (state.SelectedPresetId == current.SelectedPresetId && state.Presets.SequenceEqual(current.Presets) &&
                    state.EqualizerBands.SequenceEqual(current.EqualizerBands))) return;
            _thxState = _thxState with { Presets = state.Presets, SelectedPresetId = state.SelectedPresetId, EqualizerBands = state.EqualizerBands };
            SyncThxPresetOptions(notify: true);
            ApplyThxEqualizerState(_thxState);
            OnPropertyChanged(nameof(SelectedThxPresetIndex));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"thx poll failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private async Task RefreshThxAsync(CancellationToken cancellationToken)
    {
        if (!ThxHeadsetAdmission.IsSupported(_connection.ProductId)) return;

        if (ThxHeadsetAdmission.Check(_connection.ProductId) is
            { RebootRequired: true } rebootStatus)
        {
            // The marker exists to hide controls until the native stack answers.
            // Probe once here: a working APO clears the marker, a still-inactive
            // one keeps the reboot message.
            if (ThxHeadsetAdmission.CanProbe(_connection.ProductId, _connection.ContainerId) &&
                ThxAudioAdmission.HasRunningService(ThxHeadsetAdmission.ServiceName))
            {
                try
                {
                    var probe = await ThxController.ProbeAsync(
                        ThxAudioEndpoint.Headphones,
                        cancellationToken).ConfigureAwait(true);
                    _diagnostic?.Invoke(
                        $"thx probe availability={probe.Availability} error={probe.Error ?? "-"}");
                    if (probe.State is not null)
                    {
                        ApplyThxStatus(probe);
                        return;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    _diagnostic?.Invoke($"thx probe failed error={exception.Message}");
                }
            }

            _thxStatus = rebootStatus;
            _thxState = null;
            _thxErrorText = ThxMessage(rebootStatus.ErrorCode);
            NotifyThxStatus();
            return;
        }

        _thxStatus = await ThxHeadsetAdmission
            .CheckAsync(_connection.ProductId, cancellationToken)
            .ConfigureAwait(true);
        _diagnostic?.Invoke(
            $"thx status availability={_thxStatus.Availability} error={_thxStatus.ErrorCode ?? "-"} " +
            $"service={ThxAudioAdmission.HasService(ThxHeadsetAdmission.ServiceName)} " +
            $"running={ThxAudioAdmission.HasRunningService(ThxHeadsetAdmission.ServiceName)} " +
            $"health={ThxServiceControl.ReadServiceHealth(ThxHeadsetAdmission.ServiceName, _diagnostic)}");
        if (_thxStatus.Availability != ThxHeadsetAvailability.Available)
        {
            _thxState = null;
            _thxErrorText = ThxMessage(_thxStatus.ErrorCode);
            NotifyThxStatus();
            return;
        }

        try
        {
            ApplyThxStatus(await ThxController.ReadAsync(
                ThxAudioEndpoint.Headphones,
                cancellationToken).ConfigureAwait(true));
            if (_thxState is null)
            {
                OperationStatusText = string.Empty;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _thxState = null;
            _diagnostic?.Invoke($"thx read failed error={exception.Message}");
            _thxStatus = new(ThxHeadsetAvailability.InstalledButInactive, "ThxNativeFailure");
            _thxErrorText = ThxMessage(_thxStatus.ErrorCode);
            OperationStatusText = string.Empty;
            NotifyThxStatus();
        }
    }

    private async Task<bool> RunThxAsync(
        Func<WindowsThxHeadsetController, CancellationToken, Task<ThxAudioStatus>> action,
        CancellationToken cancellationToken)
    {
        if (!CanApplyThx || !BeginOperation()) return false;
        try
        {
            var status = await action(ThxController, cancellationToken).ConfigureAwait(true);
            if (status.State is null)
            {
                _diagnostic?.Invoke(
                    $"thx operation failed availability={status.Availability} error={status.Error ?? "-"}");
                ApplyThxStatus(status);
                OperationStatusText = string.Empty;
                return false;
            }
            ApplyThxStatus(status);
            if (status.Availability != ThxAudioAvailability.Available || !status.State.CanEdit)
            {
                _diagnostic?.Invoke($"thx write rejected error={status.Error} current={status.State.SelectedPresetId}");
                _thxErrorText = ThxMessage(status.Error);
                OperationStatusText = string.Empty;
                return false;
            }
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"thx operation failed error={exception.Message}");
            _thxErrorText = AppStrings.Text("RazerHeadsetThxRejectedInstalled");
            OperationStatusText = string.Empty;
            return false;
        }
        finally
        {
            IsBusy = false;
            NotifyThxStatus();
        }
    }

    private void ApplyThxReplayResult(ProfileDeviceApplyResult result)
    {
        var items = result.Items.Where(item => item.Key.StartsWith("headset.thx", StringComparison.Ordinal)).ToArray();
        if (items.Any(item => item.Status == ProfileSettingApplyStatus.Failed || item.Error is not null))
        {
            OperationStatusText = string.Empty;
            if (string.IsNullOrEmpty(_thxErrorText))
                _thxErrorText = AppStrings.Text("RazerHeadsetThxProfileRestoreFailed");
        }
        else if (items.Any(item => item.Status == ProfileSettingApplyStatus.Applied))
            OperationStatusText = AppStrings.Text("RazerHeadsetThxProfileRestored");
        NotifyThxStatus();
    }

    private void ApplyThxStatus(ThxAudioStatus status)
    {
        _diagnostic?.Invoke(
            $"thx result availability={status.Availability} error={status.Error ?? "-"} pid={_connection.ProductId:X4} " +
            $"spatial={status.State?.SpatialEnabled} preset={status.State?.SelectedPresetId ?? "-"} " +
            $"normalization={status.State?.SoundNormalization} bass={status.State?.BassBoost} voice={status.State?.VoiceClarity}");
        if (status.State is { } state)
        {
            ApplyThxState(state);
            _thxStatus = new ThxHeadsetStatus(ThxHeadsetAvailability.Available, null);
            ThxHeadsetAdmission.ClearRebootMarker(_connection.ProductId);
            // A missing enhancement is a failed read, not a missing capability.
            // Preserve known values and disable settings until their read succeeds.
            _thxErrorText = state.SoundNormalization is null || state.VoiceClarity is null || state.BassBoost is null ||
                state.SelectedPresetId is null || state.EqualizerBands.Count != 10 || HasUnreadThxCapture
                ? AppStrings.Text("RazerHeadsetThxPartialRead")
                : string.Empty;
        }
        else
        {
            _thxState = null;
            _thxStatus = new ThxHeadsetStatus(
                status.Error switch
                {
                    "ThxServiceMissing" or "ThxServiceBroken" =>
                        ThxHeadsetAvailability.ServiceMissing,
                    "ThxNativeMissing" => ThxHeadsetAvailability.NativeMissing,
                    _ => ThxHeadsetAvailability.InstalledButInactive,
                },
                status.Error);
            _thxErrorText = status.Error == "ThxOperationRejected" ||
                status.Error?.StartsWith("ThxOperationRejected:", StringComparison.Ordinal) == true
                ? AppStrings.Text("RazerHeadsetThxRejectedInstalled")
                : ThxMessage(status.Error);
        }
        NotifyThxStatus();
    }

    private void ApplyThxEqualizerState(ThxAudioState state)
    {
        _thxSelectedPresetIndex = state.SelectedPresetId is null
            ? -1 : state.Presets.ToList().FindIndex(preset => preset.Id == state.SelectedPresetId);
        if (ThxBands.Count == state.EqualizerBands.Count &&
            ThxBands.Select(band => band.FrequencyHertz).SequenceEqual(state.EqualizerBands.Select(band => band.FrequencyHertz)))
        {
            for (var index = 0; index < ThxBands.Count; index++)
                ThxBands[index].Level = state.EqualizerBands[index].GainDb;
        }
        else
        {
            ThxBands.Clear();
            foreach (var band in state.EqualizerBands)
                ThxBands.Add(new RazerHeadsetThxBandViewModel(band.FrequencyHertz) { Level = band.GainDb });
        }
        _thxReadback.Accept(ThxDraftPreset, ThxBands.Select(band => band.Level));
        if (state.SelectedPresetId is { } presetId)
            ConfirmAudioSetting(HeadsetAudioSetting.ThxPreset, presetId);
        else
            _confirmedAudioSettings.Remove(HeadsetAudioSetting.ThxPreset);
        ConfirmAudioSetting(HeadsetAudioSetting.ThxBands, CaptureThxBands());
    }

    private void ApplyThxState(ThxAudioState state)
    {
        _thxState = state;
        // Only successful reads establish capture visibility; null can also mean unsupported.
        _hasThxCaptureNormalization |= state.CaptureNormalization is not null;
        _hasThxCaptureVocalClarity |= state.CaptureVocalClarity is not null;
        _hasThxCaptureNoiseReduction |= state.CaptureNoiseReduction is not null;
        _hasThxCaptureVoiceGate |= state.CaptureVoiceGate is not null;
        SyncThxPresetOptions(notify: false);
        _thxSpatialEnabled = state.SpatialEnabled;
        _thxEqualizerEnabled = state.EqualizerEnabled;
        ApplyThxEqualizerState(state);

        (_thxNormalizationEnabled, _thxNormalizationLevel) = state.SoundNormalization is { } normalization
            ? (normalization.Enabled, normalization.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxNormalization, (_thxNormalizationEnabled, _thxNormalizationLevel));
        (_thxVoiceClarityEnabled, _thxVoiceClarityLevel) = state.VoiceClarity is { } voiceClarity
            ? (voiceClarity.Enabled, voiceClarity.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxVoiceClarity, (_thxVoiceClarityEnabled, _thxVoiceClarityLevel));
        (_thxBassBoostEnabled, _thxBassBoostLevel) = state.BassBoost is { } bassBoost
            ? (bassBoost.Enabled, bassBoost.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxBassBoost, (_thxBassBoostEnabled, _thxBassBoostLevel));
        (_thxSidetoneEnabled, _thxSidetoneLevel) = state.Sidetone is { } sidetone
            ? (sidetone.Enabled, sidetone.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxSidetone, (_thxSidetoneEnabled, _thxSidetoneLevel));
        (_thxCaptureNormalizationEnabled, _thxCaptureNormalizationLevel) = state.CaptureNormalization is { } captureNormalization
            ? (captureNormalization.Enabled, captureNormalization.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxCaptureNormalization, (_thxCaptureNormalizationEnabled, _thxCaptureNormalizationLevel));
        (_thxCaptureVocalClarityEnabled, _thxCaptureVocalClarityLevel) = state.CaptureVocalClarity is { } captureVocalClarity
            ? (captureVocalClarity.Enabled, captureVocalClarity.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxCaptureVocalClarity, (_thxCaptureVocalClarityEnabled, _thxCaptureVocalClarityLevel));
        (_thxCaptureNoiseReductionEnabled, _thxCaptureNoiseReductionLevel) = state.CaptureNoiseReduction is { } captureNoiseReduction
            ? (captureNoiseReduction.Enabled, captureNoiseReduction.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxCaptureNoiseReduction, (_thxCaptureNoiseReductionEnabled, _thxCaptureNoiseReductionLevel));
        (_thxCaptureVoiceGateEnabled, _thxCaptureVoiceGateLevel) = state.CaptureVoiceGate is { } captureVoiceGate
            ? (captureVoiceGate.Enabled, captureVoiceGate.LevelPercent)
            : ConfirmedAudioValue(HeadsetAudioSetting.ThxCaptureVoiceGate, (_thxCaptureVoiceGateEnabled, _thxCaptureVoiceGateLevel));
        if (!IsValkyrie && !IsGip && state.CaptureEqualizerBands is { Count: 10 } captureBands)
        {
            ApplyThxMicEqBands(captureBands);
        }
        AcceptThxAutoApplyReadback(state);
        OnPropertyChanged(string.Empty);
    }

    private static string ThxMessage(string? error) => error switch
    {
        "ThxServiceMissing" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
        "ThxNativeMissing" => AppStrings.Text("RazerHeadsetThxNativeMissing"),
        "ThxContainerMissing" => AppStrings.Text("RazerHeadsetThxContainerMissing"),
        "ThxHelperMissing" or "ThxHelperStartFailed" or "ThxHelperExited" =>
            AppStrings.Text("RazerHeadsetThxHelperFailed"),
        "ThxNativeFailure" => AppStrings.Text("RazerHeadsetThxInitializationFailed"),
        "ThxAudioEndpointRefreshFailed" =>
            AppStrings.Text("RazerHeadsetThxEndpointRefreshFailed"),
        "ThxOperationRejected" or "ThxInvalidRequest" =>
            AppStrings.Text("RazerHeadsetThxOperationRejected"),
        _ when error?.StartsWith("ThxOperationRejected:", StringComparison.Ordinal) == true =>
            AppStrings.Text("RazerHeadsetThxOperationRejected"),
        "ThxRebootRequired" => AppStrings.Text("RazerHeadsetThxRebootRequired"),
        "ThxServiceBroken" => AppStrings.Text("RazerHeadsetThxServiceBroken"),
        "ThxServiceStopped" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
        _ when error?.StartsWith("ThxHelperFailed", StringComparison.Ordinal) == true =>
            AppStrings.Text("RazerHeadsetThxHelperFailed"),
        _ => AppStrings.Text("RazerHeadsetThxFailed"),
    };

    private void NotifyThxEnhancementAvailability()
    {
        OnPropertyChanged(nameof(CanApplyThxEqualizer));
        OnPropertyChanged(nameof(CanApplyThxNormalization));
        OnPropertyChanged(nameof(CanApplyThxVoiceClarity));
        OnPropertyChanged(nameof(CanApplyThxBassBoost));
        OnPropertyChanged(nameof(CanApplyThxSidetone));
        OnPropertyChanged(nameof(CanApplyThxCaptureNormalization));
        OnPropertyChanged(nameof(CanApplyThxCaptureVocalClarity));
        OnPropertyChanged(nameof(CanApplyThxCaptureNoiseReduction));
        OnPropertyChanged(nameof(CanApplyThxCaptureVoiceGate));
    }

    private void NotifyThxStatus()
    {
        OnPropertyChanged(nameof(ThxStatusText));
        OnPropertyChanged(nameof(ThxInstallerVisibility));
        OnPropertyChanged(nameof(ThxControlsVisibility));
        OnPropertyChanged(nameof(CanInstallThx));
        OnPropertyChanged(nameof(CanApplyThx));
        NotifyThxEnhancementAvailability();
        SyncThxPresetOptions(notify: true);
        OnPropertyChanged(nameof(SelectedThxPresetIndex));
        OnPropertyChanged(nameof(ThxBandsVisibility));
        OnPropertyChanged(nameof(ThxNormalizationVisibility));
        OnPropertyChanged(nameof(ThxVoiceClarityVisibility));
        OnPropertyChanged(nameof(ThxBassBoostVisibility));
        OnPropertyChanged(nameof(ThxSidetoneVisibility));
        OnPropertyChanged(nameof(ThxCaptureVisibility));
        OnPropertyChanged(nameof(ThxCaptureStatusText));
        OnPropertyChanged(nameof(ThxCaptureNormalizationVisibility));
        OnPropertyChanged(nameof(ThxCaptureVocalClarityVisibility));
        OnPropertyChanged(nameof(ThxCaptureNoiseReductionVisibility));
        OnPropertyChanged(nameof(ThxCaptureVoiceGateVisibility));
    }

    /// <summary>
    /// Keeps the preset list reference stable so a readback does not rebuild the
    /// ComboBox and drop the selected item.
    /// </summary>
    private void SyncThxPresetOptions(bool notify)
    {
        var presets = _thxState?.Presets;
        var signature = presets is null
            ? string.Empty
            : string.Join('\u001f', presets.Select(preset =>
                $"{preset.Id}\u001e{ThxPresetDisplayNames.Get(preset)}"));
        if (StringComparer.Ordinal.Equals(_thxPresetOptionSignature, signature))
        {
            return;
        }

        _thxPresetOptionSignature = signature;
        _thxPresetOptions = presets is null
            ? []
            : presets.Select(ThxPresetDisplayNames.Get).ToArray();
        if (notify)
        {
            OnPropertyChanged(nameof(ThxPresetOptions));
        }
    }

    /// <summary>Only a completed user gesture may move the draft preset.</summary>
    internal void SelectThxPresetFromUser(int index)
    {
        if (_thxState is not { } state ||
            index < 0 || index >= state.Presets.Count ||
            index == _thxSelectedPresetIndex)
        {
            return;
        }

        _thxSelectedPresetIndex = index;
        OnPropertyChanged(nameof(SelectedThxPresetIndex));
    }
}
