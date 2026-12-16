using System.Globalization;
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
        var target = RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, ActivePresets[SelectedEqPresetIndex].Value);
        var bands = EqBands.Select(band => ToFirmwareBand(band.Level)).ToArray();
        var levels = bands.Select(FromFirmwareBand).ToArray();
        var settingsBefore = ResolveHeadsetProfileSettings();
        var storedPreset = settingsBefore?.EqPreset;
        var storedBands = settingsBefore?.EqBands;
        var storedBanks = settingsBefore?.EqBandsByPreset;
        RazerHeadsetEqSnapshot? snapshot = null;
        RazerValkyrieEqSelection? selection = null;
        var applied = await RunWriteCoreAsync(
            async token =>
            {
#if DEBUG
                if (_onboardEqQaWrite is { } preview) snapshot = await preview(target, bands, token);
                else
#endif
                if (IsValkyrie)
                {
                    await using var service = OpenValkyrieService();
                    selection = await service.ReadEqSelectionAsync(token);
                    snapshot = await service.SetPresetEqAsync(target, bands, token);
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
            },
            settings =>
            {
                settings.EqPreset = storedPreset;
                settings.EqBands = storedBands;
                settings.EqBandsByPreset = storedBanks;
            },
            () =>
            {
                SelectedEqPresetIndex = previousIndex;
                RestoreAudioBands(EqBands, previousLevels);
            },
            async token =>
            {
                try
                {
                    try { await WriteOnboardEqAsync(snapshot.EditedPreset, snapshot.EditedBands, token); }
                    finally { await WriteEqPresetHardwareAsync(snapshot.SelectedPreset, token); }
                }
                finally { await RestoreValkyrieEqSelectionAsync(selection); }
            }, cancellationToken);
        if (!saved) return;
        RestoreAudioBands(EqBands, levels);
        _eqReadback.Accept(targetIndex.ToString(CultureInfo.InvariantCulture), levels);
        ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, targetIndex);
        ConfirmAudioSetting(HeadsetAudioSetting.EqBands, levels);
    }

    private async Task<RazerHeadsetEqSnapshot> WriteOnboardEqAsync(byte preset, IReadOnlyList<byte> bands, CancellationToken token)
    {
#if DEBUG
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
        var custom = RazerHeadsetEqCatalog.EditTarget(_connection.ProductId, 0);
        var banks = profile.EqBandsByPreset ?? [];
        byte? previousPreset = null;
        RazerValkyrieEqSelection? previousSelection = null;
        if ((_connection.ProductId is 0x0565 or 0x056E) &&
            (banks.Count > 0 || ReadBandLevels(profile.EqBands) is not null))
        {
#if DEBUG
            if (_onboardEqQaWrite is null)
#endif
            {
                await using var service = OpenValkyrieService();
                previousSelection = await service.ReadEqSelectionAsync(token);
            }
        }
        try
        {
            // Old files stored only Custom, independently of the last selected preset.
            if (!banks.ContainsKey(custom.ToString("X2")) && ReadBandLevels(profile.EqBands) is { } legacy)
                previousPreset = (await WriteOnboardEqAsync(custom, legacy.Select(ToFirmwareBand).ToArray(), token)).SelectedPreset;
            foreach (var (key, curve) in banks)
            {
                if (TryParseHexByte(key) is not { } preset || !RazerHeadsetEqCatalog.CanEdit(_connection.ProductId, preset))
                    throw new InvalidDataException($"Unsupported EQ bank {key} for {_connection.ProductId:X4}.");
                if (curve.Count != 10 || Enumerable.Range(0, 10).Any(index => !curve.ContainsKey(index.ToString(CultureInfo.InvariantCulture))))
                    throw new InvalidDataException($"EQ bank {key} must contain ten bands.");
                var bands = Enumerable.Range(0, 10)
                    .Select(index => ToFirmwareBand(curve[index.ToString(CultureInfo.InvariantCulture)])).ToArray();
                var snapshot = await WriteOnboardEqAsync(preset, bands, token);
                previousPreset ??= snapshot.SelectedPreset;
            }
        }
        finally
        {
            // The caller applies the saved selection last; cancellation must also leave the old selection intact.
            try
            {
                if (previousPreset is { } previous)
                    await WriteEqPresetHardwareAsync(previous, CancellationToken.None);
            }
            finally { await RestoreValkyrieEqSelectionAsync(previousSelection); }
        }
    }
}
