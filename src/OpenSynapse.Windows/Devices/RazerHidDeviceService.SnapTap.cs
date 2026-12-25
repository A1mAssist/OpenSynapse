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
        AnalogKeyboardLayouts.TryGetSnapTap(connection.Definition.ProductId, out var layout);
        RazerAnalogKeyProtocol.ValidateSnapTapReply(layout, profileId, state, legacy);
        _legacySnapTap[connection.InstanceId] = legacy;
        return state;
    }

    private async Task<RazerAnalogSnapTapState> ReadSnapTapAsync(
        RazerHidDeviceConnection connection, byte profileId, bool legacy, CancellationToken token)
    {
        if (legacy)
        {
            var state = await GetKeyboardKillSwitchAsync(connection, profileId, token).ConfigureAwait(false);
            if ((state.KeyId1 == 0) != (state.KeyId2 == 0) ||
                (state.KeyId1 != 0 && state.KeyId1 == state.KeyId2))
                throw new InvalidDataException("Razer response has a malformed Snap Tap pair.");
            return new RazerAnalogSnapTapState(state.ClassId, state.Enabled,
                state.KeyId1 == 0 ? [] : [new(state.KeyId1, state.KeyId2, 0)]);
        }

        var request = RazerAnalogKeyProtocol.CreateGetAnalogSnapTapRequest(MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection, new RazerHidRequest("razer_keyboard_get_snap_tap", request),
            token).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogSnapTap(response);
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
        if (legacy)
        {
            var pair = pairs.Count == 0 ? default : pairs[0];
            return SetKeyboardKillSwitchAsync(connection, profileId, enabled, pair.KeyId1, pair.KeyId2,
                cancellationToken, mirrorActiveSlot);
        }
        return ExecuteKeyboardProfileWriteAsync(connection, profileId, mirrorActiveSlot, "razer_keyboard_set_snap_tap",
            profile => RazerAnalogKeyProtocol.CreateSetAnalogSnapTapRequest(
                MiddlewareTransactionId, profile, enabled, pairs), cancellationToken);
    }
}
