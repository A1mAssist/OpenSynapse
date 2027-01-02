using System.Globalization;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private Func<CancellationToken, Task<string?>>? PrepareEqBandsAutoApply()
    {
        var presetIndex = SelectedEqPresetIndex;
        var banked = RazerHeadsetEqCatalog.HasPresetBanks(_connection.ProductId);
        return PrepareAudioSetting(HeadsetAudioSetting.EqBands,
            EqBands.Select(band => band.Level).ToArray(),
            values =>
            {
                if (banked) SelectedEqPresetIndex = presetIndex;
                RestoreAudioBands(EqBands, values);
            }, ApplyEqBandsAsync,
            (left, right) => left.SequenceEqual(right) && (!banked ||
                ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, -1) == presetIndex));
    }

    private async Task ApplyOnboardEqBandsAsync(CancellationToken cancellationToken)
    {
        var previousIndex = ConfirmedAudioValue(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        var previousLevels = ConfirmedAudioValue(HeadsetAudioSetting.EqBands, EqBands.Select(band => band.Level).ToArray());
        var target = RazerHeadsetEqCatalog.EditTarget(
            _connection.ProductId, ActivePresets[SelectedEqPresetIndex].Value);
        var bands = EqBands.Select(band => ToFirmwareBand(band.Level)).ToArray();
        var levels = bands.Select(FromFirmwareBand).ToArray();
        var settingsBefore = ResolveHeadsetProfileSettings();
        var storedPreset = settingsBefore?.EqPreset;
        var storedBands = settingsBefore?.EqBands;
        var storedBanks = settingsBefore?.EqBandsByPreset;
        RazerHeadsetEqSnapshot? snapshot = null;
        RazerValkyrieEqSelection? selection = null;
        RazerHeadsetEqualizerState? equalizer = null;
        ThxAudioState? previousThx = null;
        ThxAudioStatus? thxStatus = null;
        var applied = await RunWriteCoreAsync(
            async token =>
            {
#if OPENSYNAPSE_PRIVATE_QA
                if (_onboardEqQaWrite is { } preview) snapshot = await preview(target, bands, token);
                else
#endif
                if (IsValkyrie)
                {
                    previousThx = await ReadThxRenderEqSnapshotAsync(token);
                    try
                    {
                        await using (var service = OpenValkyrieService())
                        {
                            selection = await service.ReadEqSelectionAsync(token);
                            snapshot = await service.SetPresetEqAsync(target, bands, token);
                            if (previousThx is not null && snapshot is not null)
                            {
                                equalizer = await service.ReadEqualizerAsync(10, token);
                            }
                        }
                        if (previousThx is not null && snapshot is not null)
                        {
                            if (equalizer is null || equalizer.Preset != target ||
                                equalizer.Bands is not { Count: 10 } currentBands)
                            {
                                throw new IOException("EQ curve readback did not match the edited preset.");
                            }
                            levels = currentBands.Select(FromFirmwareBand).ToArray();
                            thxStatus = await ApplyThxRenderEqAsync(previousThx, target, levels, token);
                        }
                    }
                    catch (Exception original) when (previousThx is not null && snapshot is not null)
                    {
                        var failures = new List<string>();
                        try { await RestoreOnboardEqSnapshotAsync(snapshot, selection, CancellationToken.None); }
                        catch (Exception error) { failures.Add(error.Message); }
                        try { await RestoreThxRenderEqAsync(previousThx, CancellationToken.None); }
                        catch (Exception error) { failures.Add(error.Message); }
                        if (failures.Count > 0)
                        {
                            throw new InvalidOperationException(
                                $"EQ edit failed: {original.Message}. Restore failed: {string.Join("; ", failures)}",
                                original);
                        }
                        throw;
                    }
                }
                else snapshot = await WriteOnboardEqAsync(target, bands, token);
            }, cancellationToken);
        if (!applied || snapshot is null)
        {
            SelectedEqPresetIndex = previousIndex;
            RestoreAudioBands(EqBands, previousLevels);
            return;
        }

        SelectEqReadback(target);
        var targetIndex = SelectedEqPresetIndex;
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
                settings.EqPreset = target.ToString("X2");
                settings.EqBandsByPreset = new(settings.EqBandsByPreset ?? [], StringComparer.OrdinalIgnoreCase)
                {
                    [target.ToString("X2")] = levels.Select((value, index) => (value, index))
                        .ToDictionary(item => item.index.ToString(CultureInfo.InvariantCulture), item => item.value),
                };
                if (target == RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, 0))
                    settings.EqBands = ToBandMap(levels);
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
                settings.EqPreset = storedPreset;
                settings.EqBands = storedBands;
                settings.EqBandsByPreset = storedBanks;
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
                RestoreAudioBands(EqBands, previousLevels);
            },
            async token =>
            {
                Exception? rollbackFailure = null;
                try { await RestoreOnboardEqSnapshotAsync(snapshot, selection, token); }
                catch (Exception error) { rollbackFailure = error; }
                if (previousThx is not null)
                {
                    try { ApplyThxStatus(await RestoreThxRenderEqAsync(previousThx, token)); }
                    catch (Exception error) { rollbackFailure ??= error; }
                }
                if (rollbackFailure is not null) throw rollbackFailure;
            }, cancellationToken);
        if (!saved) return;
        RestoreAudioBands(EqBands, levels);
        _eqReadback.Accept(targetIndex.ToString(CultureInfo.InvariantCulture), levels);
        ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, targetIndex);
        ConfirmAudioSetting(HeadsetAudioSetting.EqBands, levels);
        if (thxStatus is not null) ApplyThxStatus(thxStatus);
    }

    private async Task RestoreOnboardEqSnapshotAsync(
        RazerHeadsetEqSnapshot snapshot,
        RazerValkyrieEqSelection? selection,
        CancellationToken token)
    {
        if (RazerHeadsetEqCatalog.UsesPositionSlots(_connection.ProductId))
        {
            await using var service = OpenValkyrieService();
            await service.RestoreSlotEqAsync(snapshot, token);
            return;
        }
        try
        {
            try { await WriteOnboardEqAsync(snapshot.EditedPreset, snapshot.EditedBands, token); }
            finally { await WriteEqPresetHardwareAsync(snapshot.SelectedPreset, token); }
        }
        finally { await RestoreValkyrieEqSelectionAsync(selection); }
    }

    private async Task<RazerHeadsetEqSnapshot> WriteOnboardEqAsync(byte preset, IReadOnlyList<byte> bands, CancellationToken token)
    {
#if OPENSYNAPSE_PRIVATE_QA
        if (_onboardEqQaWrite is { } preview) return await preview(preset, bands, token);
#endif
        if (IsValkyrie)
        {
            await using var service = OpenValkyrieService();
            return await service.SetPresetEqAsync(preset, bands, token);
        }
        else
        {
            await using var service = new RazerMxicHeadsetService(
                _connection.ProductId, _connection.DevicePath, _diagnostic, _connection.ContainerId);
            return await service.SetPresetEqAsync(preset, bands, token);
        }
    }

    private async Task RestoreValkyrieEqSelectionAsync(RazerValkyrieEqSelection? selection)
    {
        if (selection is null) return;
        await using var service = OpenValkyrieService();
        await service.RestoreEqSelectionAsync(selection, CancellationToken.None);
    }

    private async Task ApplyPersistedOnboardEqAsync(HeadsetProfileSettings profile, CancellationToken token)
    {
        var custom = RazerHeadsetEqCatalog.UsesPositionSlots(_connection.ProductId)
            ? TryParseHexByte(profile.EqPreset) : RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, 0);
        var banks = profile.EqBandsByPreset ?? [];
        var snapshots = new List<RazerHeadsetEqSnapshot>();
        RazerValkyrieEqSelection? previousSelection = null;
        if ((_connection.ProductId is 0x0565 or 0x056E) &&
            (banks.Count > 0 || ReadBandLevels(profile.EqBands) is not null))
        {
#if OPENSYNAPSE_PRIVATE_QA
            if (_onboardEqQaWrite is null)
#endif
            {
                await using var service = OpenValkyrieService();
                previousSelection = await service.ReadEqSelectionAsync(token);
            }
        }
        try
        {
            // A legacy curve has no slot identity once physical banks have been saved.
            if ((!RazerHeadsetEqCatalog.UsesPositionSlots(_connection.ProductId) || banks.Count == 0) &&
                ReadBandLevels(profile.EqBands) is { } legacy && (custom is null || !banks.ContainsKey(custom.Value.ToString("X2"))))
                snapshots.Add(await WriteOnboardEqAsync(custom ?? throw new InvalidDataException("Saved EQ curve has no physical slot."),
                    legacy.Select(ToFirmwareBand).ToArray(), token));
            foreach (var (key, curve) in banks)
            {
                if (TryParseHexByte(key) is not { } preset || !RazerHeadsetEqCatalog.CanEdit(_connection.ProductId, preset))
                    throw new InvalidDataException($"Unsupported EQ bank {key} for {_connection.ProductId:X4}.");
                if (curve.Count != 10 || Enumerable.Range(0, 10).Any(index => !curve.ContainsKey(index.ToString(CultureInfo.InvariantCulture))))
                    throw new InvalidDataException($"EQ bank {key} must contain ten bands.");
                var bands = Enumerable.Range(0, 10)
                    .Select(index => ToFirmwareBand(curve[index.ToString(CultureInfo.InvariantCulture)])).ToArray();
                snapshots.Add(await WriteOnboardEqAsync(preset, bands, token));
            }
            // The caller applies the saved selection last.
            if (snapshots.Count > 0)
                await WriteEqPresetHardwareAsync(snapshots[0].SelectedPreset, CancellationToken.None);
            await RestoreValkyrieEqSelectionAsync(previousSelection);
        }
        catch (Exception original)
        {
            var failures = new List<Exception>();
            for (var index = snapshots.Count - 1; index >= 0; index--)
            {
                try { await RestoreOnboardEqSnapshotAsync(snapshots[index], null, CancellationToken.None); }
                catch (Exception error) { failures.Add(error); }
            }
            try { await RestoreValkyrieEqSelectionAsync(previousSelection); }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"EQ profile replay failed: {original.Message}. Restore failed: {string.Join("; ", failures.Select(error => error.Message))}",
                    new AggregateException(new[] { original }.Concat(failures)));
            throw;
        }
    }
}
