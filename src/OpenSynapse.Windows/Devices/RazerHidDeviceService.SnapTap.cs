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

    internal bool UsesLegacySnapTap(RazerHidDeviceConnection connection) =>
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

    internal async Task<RazerAnalogSnapTapState> ReadSnapTapAsync(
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

    internal Task WriteSnapTapAsync(RazerHidDeviceConnection connection, RazerAnalogSnapTapState value,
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
        RunExclusiveAsync(connection, token => RazerKeyboardSnapTap.ApplyAsync(
            this, connection, slot, enabled, pairs, token), cancellationToken);
}
