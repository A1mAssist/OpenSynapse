using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerValkyrieEqSelection(byte? Group, byte Preset, bool Enabled);

public sealed partial class RazerValkyrieHeadsetService
{
    private bool _eqGroupUnavailable;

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
        byte? group = null;
        if (!_eqGroupUnavailable)
        {
            try
            {
                group = (await QueryAsync(
                    RazerValkyrieHeadsetProtocol.CreateRequest(RazerMxicWire.Request("eq-group")), RazerMxicWire.Header("eq-group"),
                    "read EQ group", token).ConfigureAwait(false))[0];
            }
            catch (NotSupportedException)
            {
                // BlackShark V2 HyperSpeed declares one standard bank and rejects the
                // shared multi-group query with status 5. Keep group routing disabled
                // for this firmware; preset, bands and hardware EQ stay usable.
                _eqGroupUnavailable = true;
                _diagnostic?.Invoke(
                    $"{_profile} has no readable EQ group; using its active standard bank.");
            }
        }
        var preset = RazerValkyrieHeadsetProtocol.ReadEqPreset(await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqPreset(), RazerValkyrieHeadsetProtocol.EqPresetHeader,
            "snapshot EQ selection", token).ConfigureAwait(false));
        var enabled = (await QueryAsync(
            RazerValkyrieHeadsetProtocol.CreateRequest(RazerMxicWire.Request("hardware-eq")), RazerMxicWire.Header("hardware-eq"),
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
            // The hardware EQ switch belongs to the THX spatial route (enable: THX
            // off first; disable: firmware first); preset and curve edits must
            // preserve it instead of re-enabling firmware EQ behind THX.
            if (previous.Group is not null)
                await SetEqRouteFieldAsync("eq-group", 1, "EQ group", token).ConfigureAwait(false);
            await operation(token).ConfigureAwait(false);
        }
        catch (Exception original)
        {
            if (await RestoreEqSelectionCoreAsync(previous).ConfigureAwait(false) is { } error)
                throw new InvalidOperationException($"EQ edit failed: {original.Message}. Restore failed: {error}", original);
            throw;
        }
    }

    public Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (_profile != HeadsetProfile.OdessaT2Wireless)
            return Task.FromException(new NotSupportedException(
                "This headset has no Odessa hardware EQ switch."));
        return ExecuteEqAsync(
            token => SetEqRouteFieldAsync(
                "hardware-eq", enabled ? (byte)1 : (byte)0, "hardware EQ enabled", token),
            cancellationToken);
    }

    private Task SetEqRouteFieldAsync(string command, byte value, string label, CancellationToken token) =>
        WriteAsync(RazerValkyrieHeadsetProtocol.CreateRequest(RazerMxicWire.Request(command)), RazerMxicWire.Header(command),
            RazerValkyrieHeadsetProtocol.ReadEqPreset, value,
            requested => RazerValkyrieHeadsetProtocol.CreateRequest(RazerMxicWire.Request("set-" + command), [requested]),
            RazerMxicWire.Header("set-" + command), actual => actual == value, label, token);

    private async Task<string?> RestoreEqSelectionCoreAsync(RazerValkyrieEqSelection selection)
    {
        var groupError = selection.Group is not { } group ? null : await RestoreEqFieldAsync(
            () => SetEqRouteFieldAsync("eq-group", group, "EQ group", CancellationToken.None), "group").ConfigureAwait(false);
        // Do not select a preset in a group whose restoration failed.
        var presetError = groupError is null ? await RestoreEqFieldAsync(
            () => ReplayEqPresetAsync(selection.Preset), "preset").ConfigureAwait(false) : null;
        var enabledError = await RestoreEqFieldAsync(
            () => SetEqRouteFieldAsync("hardware-eq", selection.Enabled ? (byte)1 : (byte)0, "hardware EQ enabled", CancellationToken.None),
            "enabled").ConfigureAwait(false);
        return groupError is null && presetError is null && enabledError is null
            ? null : $"{groupError} {presetError} {enabledError}".Trim();
    }
}
