using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly ConcurrentDictionary<string, bool> _legacySnapTap =
        new(StringComparer.OrdinalIgnoreCase);

    public int GetAnalogSnapTapPairLimit(RazerHidDeviceConnection connection) =>
        UsesLegacySnapTap(connection) ? 1 : RazerAnalogKeyProtocol.MaxSnapTapPairs;

    private bool UsesLegacySnapTap(RazerHidDeviceConnection connection) =>
        _legacySnapTap.TryGetValue(connection.InstanceId, out var legacy)
            ? legacy
            // These bundles expose killSwitch, not the newer multi-pair snapTap feature.
            : connection.Definition.ProductId is 0x02A6 or 0x02A7;

    public async Task<RazerAnalogSnapTapState> GetAnalogSnapTapAsync(
        RazerHidDeviceConnection connection, byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var legacy = UsesLegacySnapTap(connection);
        RazerAnalogSnapTapState state;
        try
        {
            state = await ReadSnapTapAsync(connection, profileId, legacy, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException) when (connection.Definition.ProductId != 0x02EB &&
            !AnalogKeyboardLayouts.IsSnapTapOnly(connection.Definition.ProductId))
        {
            // Negotiate with reads only; a failed write must never switch protocols.
            legacy = !legacy;
            state = await ReadSnapTapAsync(connection, profileId, legacy, cancellationToken).ConfigureAwait(false);
        }
        _legacySnapTap[connection.InstanceId] = legacy;
        return state;
    }

    private async Task<RazerAnalogSnapTapState> ReadSnapTapAsync(
        RazerHidDeviceConnection connection, byte profileId, bool legacy, CancellationToken token)
    {
        RazerAnalogSnapTapState result;
        if (legacy)
        {
            var state = await GetKeyboardKillSwitchAsync(connection, profileId, token).ConfigureAwait(false);
            if ((state.KeyId1 == 0) != (state.KeyId2 == 0) ||
                (state.KeyId1 != 0 && state.KeyId1 == state.KeyId2))
                throw new InvalidDataException("Razer response has a malformed Snap Tap pair.");
            result = new RazerAnalogSnapTapState(state.ClassId, state.Enabled,
                state.KeyId1 == 0 ? [] : [new(state.KeyId1, state.KeyId2, 0)]);
        }
        else
        {
            var request = RazerAnalogKeyProtocol.CreateGetAnalogSnapTapRequest(MiddlewareTransactionId, profileId);
            var response = await ExecuteAsync(connection, new RazerHidRequest("razer_keyboard_get_snap_tap", request),
                token).ConfigureAwait(false);
            result = RazerAnalogKeyProtocol.ParseAnalogSnapTap(response);
        }
        AnalogKeyboardLayouts.TryGetSnapTap(connection.Definition.ProductId, out var layout);
        RazerAnalogKeyProtocol.ValidateSnapTapReply(layout, profileId, result, legacy);
        return result;
    }

    public Task SetAnalogSnapTapAsync(
        RazerHidDeviceConnection connection, byte profileId, bool enabled,
        IReadOnlyList<RazerAnalogSnapTapPair> pairs, CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        var legacy = UsesLegacySnapTap(connection);
        AnalogKeyboardLayouts.TryGetSnapTap(connection.Definition.ProductId, out var layout);
        RazerAnalogKeyProtocol.ValidateSnapTap(layout, enabled, pairs, legacy);
        if (mirrorActiveSlot && profileId > 1 && UsesOnboardProfilePointer(connection.Definition.ProductId))
            return ApplyAnalogSnapTapAsync(connection, profileId, enabled, pairs, cancellationToken);
        return WriteSnapTapAsync(connection, new(profileId, enabled, pairs), legacy, cancellationToken);
    }

    private Task WriteSnapTapAsync(RazerHidDeviceConnection connection, RazerAnalogSnapTapState value,
        bool legacy, CancellationToken token, bool mirrorActiveSlot = false, Func<Task>? beforeAttempt = null)
    {
        if (legacy)
        {
            var pair = value.Pairs.FirstOrDefault();
            return ExecuteKeyboardProfileWriteAsync(connection, value.ProfileId, mirrorActiveSlot, "razer_keyboard_set_kill_switch",
                profile => RazerAnalogKeyProtocol.CreateSetKeyboardKillSwitchRequest(
                    MiddlewareTransactionId, profile, value.Enabled, pair.KeyId1, pair.KeyId2), token, beforeAttempt: beforeAttempt);
        }
        return ExecuteKeyboardProfileWriteAsync(connection, value.ProfileId, false, "razer_keyboard_set_snap_tap",
            profile => RazerAnalogKeyProtocol.CreateSetAnalogSnapTapRequest(
                MiddlewareTransactionId, profile, value.Enabled, value.Pairs), token, beforeAttempt: beforeAttempt);
    }

    // Profiles store only the switch. A manual edit can also replace the preset's pairs.
    internal Task<Func<CancellationToken, Task>?> ApplyAnalogSnapTapAsync(RazerHidDeviceConnection connection,
        byte slot, bool enabled, IReadOnlyList<RazerAnalogSnapTapPair>? pairs, CancellationToken cancellationToken) =>
        RunExclusiveAsync<Func<CancellationToken, Task>?>(connection, async token =>
        {
            var mirror = UsesOnboardProfilePointer(connection.Definition.ProductId);
            if (mirror && slot <= 1) throw new RazerReportMismatchException("Snap Tap requires an active preset.");
            var preset = await GetAnalogSnapTapAsync(connection, slot, token).ConfigureAwait(false);
            var legacy = UsesLegacySnapTap(connection);
            var live = mirror ? await ReadSnapTapAsync(connection, 1, legacy, token).ConfigureAwait(false) : null;
            var target = preset with { Enabled = enabled, Pairs = pairs ?? preset.Pairs };
            var changePreset = !Matches(preset, target);
            if (changePreset || live is not null && !Matches(live, target))
            {
                AnalogKeyboardLayouts.TryGetSnapTap(connection.Definition.ProductId, out var layout);
                RazerAnalogKeyProtocol.ValidateSnapTap(layout, enabled, target.Pairs, legacy);
            }
            var wrotePreset = false;
            var wroteLive = false;
            try
            {
                if (changePreset) await WriteAsync(target, token).ConfigureAwait(false);
                if (live is not null)
                {
                    // Some firmware updates the working copy when the preset write leaves driver mode.
                    var current = changePreset ? await ReadSnapTapAsync(connection, 1, legacy, token).ConfigureAwait(false) : live;
                    if (!Matches(current, target))
                    {
                        await WriteAsync(target with { ProfileId = 1 }, token).ConfigureAwait(false);
                        await VerifyAsync(target, token).ConfigureAwait(false);
                    }
                    await ConfirmMirrorSlotAsync(connection, slot, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                return wrotePreset || wroteLive ? RestoreAsync : null;
            }
            catch (Exception failure) when (wrotePreset || wroteLive)
            {
                try { await RestoreAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback) { throw new AggregateException("Snap Tap apply and restore failed.", failure, rollback); }
                throw;
            }

            static bool Matches(RazerAnalogSnapTapState actual, RazerAnalogSnapTapState expected) =>
                actual.Enabled == expected.Enabled && actual.Pairs.SequenceEqual(expected.Pairs);

            async Task VerifyAsync(RazerAnalogSnapTapState expected, CancellationToken ct)
            {
                var actual = await ReadSnapTapAsync(connection, expected.ProfileId, legacy, ct).ConfigureAwait(false);
                if (!Matches(actual, expected))
                    throw new InvalidDataException($"Snap Tap readback did not match profile {expected.ProfileId}.");
            }

            async Task WriteAsync(RazerAnalogSnapTapState value, CancellationToken ct, bool restoring = false)
            {
                async Task BeforeAttemptAsync()
                {
                    if (mirror && (!restoring || value.ProfileId == 1))
                        await ConfirmMirrorSlotAsync(connection, slot, ct).ConfigureAwait(false);
                    // An acknowledgement can be lost after the device accepted the write.
                    if (value.ProfileId == slot) wrotePreset = true;
                    else wroteLive = true;
                }
                await WriteSnapTapAsync(connection, value, legacy, ct, beforeAttempt: BeforeAttemptAsync).ConfigureAwait(false);
                await VerifyAsync(value, ct).ConfigureAwait(false);
            }

            async Task RestoreAsync(CancellationToken ct)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await RunExclusiveAsync(connection, async restore =>
                {
                    var failures = new List<Exception>();
                    if (wrotePreset)
                    {
                        try { await WriteAsync(preset, restore, restoring: true).ConfigureAwait(false); }
                        catch (Exception error) { failures.Add(error); }
                    }
                    if (live is not null)
                    {
                        try
                        {
                            // A preset write may also have changed slot 1 without a separate live write.
                            if (wroteLive || !Matches(await ReadSnapTapAsync(connection, 1, legacy, restore).ConfigureAwait(false), live))
                            {
                                await WriteAsync(live, restore, restoring: true).ConfigureAwait(false);
                                await VerifyAsync(preset, restore).ConfigureAwait(false);
                            }
                        }
                        catch (Exception error) { failures.Add(error); }
                    }
                    if (failures.Count > 0) throw new AggregateException("Snap Tap restore failed.", failures);
                }, timeout.Token).ConfigureAwait(false);
            }
        }, cancellationToken);
}
