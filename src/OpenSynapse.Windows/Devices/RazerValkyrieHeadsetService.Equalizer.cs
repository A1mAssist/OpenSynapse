using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerValkyrieHeadsetService
{
    public async Task<RazerHeadsetEqualizerState> ReadEqualizerAsync(
        int bandCount, CancellationToken cancellationToken = default)
    {
        if (bandCount is not (0 or 10)) throw new ArgumentOutOfRangeException(nameof(bandCount));
        if (_backoff?.IsCoolingDown == true)
            throw new IOException("AudioValkyrie equalizer read is temporarily unavailable.");
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadEqualizerCoreAsync(bandCount, cancellationToken).ConfigureAwait(false); }
        finally { _eqGate.Release(); }
    }

    private async Task<RazerHeadsetEqualizerState> ReadEqualizerCoreAsync(
        int bandCount, CancellationToken cancellationToken)
    {
        if (UsesEqSlots) return await ReadSlotEqualizerAsync(bandCount != 0, cancellationToken).ConfigureAwait(false);
        var preset = RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader,
            "EQ preset", cancellationToken).ConfigureAwait(false));
        var bands = bandCount == 0 ? null : RazerValkyrieHeadsetProtocol.ReadEqBands(await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile),
            _eqBandsWithProfile ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader
                : RazerValkyrieHeadsetProtocol.EqBandsBareHeader,
            "EQ bands", cancellationToken).ConfigureAwait(false), _eqBandsWithProfile);
        return new(preset, bands);
    }

    private readonly SemaphoreSlim _eqGate = new(1, 1);

    public Task SetEqPresetAsync(byte preset, CancellationToken cancellationToken = default) =>
        ExecuteEqAsync(token => ExecuteRoutedEqCoreAsync(
            inner => SetEqPresetCoreAsync(preset, inner), token), cancellationToken);

    private Task SetEqPresetCoreAsync(byte preset, CancellationToken cancellationToken) =>
        UsesEqSlots ? EditSlotEqAsync(preset, null, cancellationToken) : WriteAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqPreset(),
            RazerValkyrieHeadsetProtocol.EqPresetHeader,
            RazerValkyrieHeadsetProtocol.ReadEqPreset,
            preset,
            RazerValkyrieHeadsetProtocol.CreateSetEqPreset,
            RazerValkyrieHeadsetProtocol.SetEqPresetHeader,
            value => value == preset,
            "EQ preset",
            cancellationToken);

    public Task SetEqBandsAsync(IReadOnlyList<byte> bands, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count != 10) throw new ArgumentException("Invalid EQ band count.", nameof(bands));
        return ExecuteEqAsync(token => ExecuteRoutedEqCoreAsync(
            inner => SetEqBandsCoreAsync(bands, inner), token), cancellationToken);
    }

    public Task SetCustomEqAsync(byte preset, IReadOnlyList<byte> bands, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (OpenSynapse.Core.Devices.RazerHeadsetEqCatalog.CanEdit(_productId, preset))
            return SetPresetEqAsync(preset, bands, cancellationToken);
        var requested = bands.ToArray();
        if (requested.Length != 10) throw new ArgumentException("Invalid EQ band count.", nameof(bands));
        return ExecuteEqAsync(async token =>
        {
            var previousPreset = RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(
                RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader,
                "snapshot EQ preset", token).ConfigureAwait(false));
            var previousBands = RazerValkyrieHeadsetProtocol.ReadEqBands(await QueryAsync(
                RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile),
                _eqBandsWithProfile ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader : RazerValkyrieHeadsetProtocol.EqBandsBareHeader,
                "snapshot EQ bands", token).ConfigureAwait(false), _eqBandsWithProfile);
            try
            {
                await SetEqPresetCoreAsync(preset, token).ConfigureAwait(false);
                await SetEqBandsCoreAsync(requested, token).ConfigureAwait(false);
            }
            catch (Exception original)
            {
                // Both fields belong to this operation. A failed restoration must not
                // prevent the other field from being restored or hide the original error.
                var bandsError = await RestoreEqFieldAsync(() => ReplayEqBandsAsync(previousBands), "bands").ConfigureAwait(false);
                var presetError = await RestoreEqFieldAsync(() => ReplayEqPresetAsync(previousPreset), "preset").ConfigureAwait(false);
                if (bandsError is not null || presetError is not null)
                    throw new InvalidOperationException($"Custom EQ failed: {original.Message}. Previous EQ could not be fully restored: {bandsError} {presetError}", original);
                throw;
            }
        }, cancellationToken);
    }

    private async Task ExecuteEqAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await operation(cancellationToken).ConfigureAwait(false); }
        finally { _eqGate.Release(); }
    }

    public async Task<RazerHeadsetEqSnapshot> SetPresetEqAsync(
        byte preset, IReadOnlyList<byte> bands, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (!OpenSynapse.Core.Devices.RazerHeadsetEqCatalog.CanEdit(_productId, preset))
            throw new ArgumentOutOfRangeException(nameof(preset));
        var requested = bands.ToArray();
        if (requested.Length != 10) throw new ArgumentException("Invalid EQ band count.", nameof(bands));
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (UsesEqSlots) return await EditSlotEqAsync(preset, requested, cancellationToken).ConfigureAwait(false);
            RazerHeadsetEqSnapshot? snapshot = null;
            await ExecuteRoutedEqCoreAsync(async routedToken =>
            {
                snapshot = await RazerHeadsetEqBankEdit.ApplyAsync(preset, requested,
                    async token => RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(
                        RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader, "EQ preset", token).ConfigureAwait(false)),
                    SetEqPresetCoreAsync,
                    async token => RazerValkyrieHeadsetProtocol.ReadEqBands(await QueryAsync(
                        RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile),
                        _eqBandsWithProfile ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader : RazerValkyrieHeadsetProtocol.EqBandsBareHeader,
                        "EQ bank", token).ConfigureAwait(false), _eqBandsWithProfile),
                    (values, token) => SetEqBandsCoreAsync(values, token), routedToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            return snapshot!;
        }
        finally { _eqGate.Release(); }
    }

    private async Task<string?> RestoreEqFieldAsync(Func<Task> restore, string field)
    {
        try { await restore().ConfigureAwait(false); return null; }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"restore custom EQ {field} failed: {exception.Message}");
            return $"{field}: {exception.Message}";
        }
    }

    private async Task ReplayEqPresetAsync(byte preset)
    {
        await QueryAsync(RazerValkyrieHeadsetProtocol.CreateSetEqPreset(preset), RazerValkyrieHeadsetProtocol.SetEqPresetHeader, "restore EQ preset", CancellationToken.None).ConfigureAwait(false);
        var actual = RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader, "verify restored EQ preset", CancellationToken.None).ConfigureAwait(false));
        if (actual != preset) throw new InvalidOperationException("Restored EQ preset did not match.");
    }
    private async Task ReplayEqBandsAsync(byte[] bands)
    {
        var normalized = NormalizeEqBands(bands);
        await QueryAsync(CreateEqBandsWriteRequest(normalized), RazerValkyrieHeadsetProtocol.SetEqBandsHeader, "restore EQ bands", CancellationToken.None).ConfigureAwait(false);
        var actual = RazerValkyrieHeadsetProtocol.ReadEqBands(await QueryAsync(RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile), _eqBandsWithProfile ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader : RazerValkyrieHeadsetProtocol.EqBandsBareHeader, "verify restored EQ bands", CancellationToken.None).ConfigureAwait(false), _eqBandsWithProfile);
        if (!actual.SequenceEqual(normalized)) throw new InvalidOperationException("Restored EQ bands did not match.");
    }
}
