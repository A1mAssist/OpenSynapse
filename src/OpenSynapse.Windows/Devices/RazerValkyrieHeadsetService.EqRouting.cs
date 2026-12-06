using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerValkyrieEqSelection(byte Group, byte Preset, bool Enabled);

public sealed partial class RazerValkyrieHeadsetService
{
    // Odessa's Standard bank and hardware-EQ switch are independent of preset/curve.
    public async Task<RazerValkyrieEqSelection?> ReadEqSelectionAsync(CancellationToken cancellationToken = default)
    {
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadEqSelectionCoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { _eqGate.Release(); }
    }

    public Task RestoreEqSelectionAsync(RazerValkyrieEqSelection selection, CancellationToken cancellationToken = default) =>
        ExecuteEqAsync(async _ =>
        {
            if (_profile != HeadsetProfile.OdessaT2Wireless)
                throw new NotSupportedException("This headset has no Odessa EQ routing.");
            if (await RestoreEqSelectionCoreAsync(selection).ConfigureAwait(false) is { } error)
                throw new InvalidOperationException($"EQ selection could not be fully restored: {error}");
        }, cancellationToken);

    private async Task<RazerValkyrieEqSelection?> ReadEqSelectionCoreAsync(CancellationToken token)
    {
        if (_profile != HeadsetProfile.OdessaT2Wireless) return null;
        var group = (await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateRequest([0x1D, 0, 0]), [0x1D, 1, 1],
            "read EQ group", token).ConfigureAwait(false))[0];
        var preset = RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader,
            "snapshot EQ selection", token).ConfigureAwait(false));
        var enabled = (await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateRequest([0x1E, 0, 0]), [0x1E, 1, 1],
            "read hardware EQ enabled", token).ConfigureAwait(false))[0] == 1;
        return new(group, preset, enabled);
    }

    private async Task ExecuteRoutedEqCoreAsync(
        Func<CancellationToken, Task> operation, CancellationToken token)
    {
        var previous = await ReadEqSelectionCoreAsync(token).ConfigureAwait(false);
        if (previous is null)
        {
            await operation(token).ConfigureAwait(false);
            return;
        }
        try
        {
            // Same order as setAllPresetEQToOBM: group, preset, bare ten-band curve.
            await SetEqRouteFieldAsync(0x1D, 1, "EQ group", token).ConfigureAwait(false);
            await SetEqRouteFieldAsync(0x1E, 1, "hardware EQ enabled", token).ConfigureAwait(false);
            await operation(token).ConfigureAwait(false);
        }
        catch (Exception original)
        {
            if (await RestoreEqSelectionCoreAsync(previous).ConfigureAwait(false) is { } error)
                throw new InvalidOperationException($"EQ edit failed: {original.Message}. Restore failed: {error}", original);
            throw;
        }
    }

    private Task SetEqRouteFieldAsync(byte command, byte value, string label, CancellationToken token) =>
        WriteAsync(RazerValkyrieHeadsetProtocol.CreateRequest([command, 0, 0]), [command, 1, 1],
            RazerValkyrieHeadsetProtocol.ReadEqPreset, value,
            requested => RazerValkyrieHeadsetProtocol.CreateRequest([(byte)(command | 0x80), 0, 1], [requested]),
            [(byte)(command | 0x80), 1, 1], actual => actual == value, label, token);

    private async Task<string?> RestoreEqSelectionCoreAsync(RazerValkyrieEqSelection selection)
    {
        var groupError = await RestoreEqFieldAsync(
            () => SetEqRouteFieldAsync(0x1D, selection.Group, "EQ group", CancellationToken.None), "group").ConfigureAwait(false);
        // Do not select a preset in a group whose restoration failed.
        var presetError = groupError is null ? await RestoreEqFieldAsync(
            () => ReplayEqPresetAsync(selection.Preset), "preset").ConfigureAwait(false) : null;
        var enabledError = await RestoreEqFieldAsync(
            () => SetEqRouteFieldAsync(0x1E, selection.Enabled ? (byte)1 : (byte)0, "hardware EQ enabled", CancellationToken.None),
            "enabled").ConfigureAwait(false);
        return groupError is null && presetError is null && enabledError is null
            ? null : $"{groupError} {presetError} {enabledError}".Trim();
    }
}
