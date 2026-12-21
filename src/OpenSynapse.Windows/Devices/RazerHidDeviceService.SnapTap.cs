using System.Collections.Concurrent;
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
        catch (NotSupportedException)
        {
            // Negotiate with reads only; a failed write must never switch protocols.
            legacy = !legacy;
            state = await ReadSnapTapAsync(connection, profileId, legacy, cancellationToken).ConfigureAwait(false);
        }
        if (state.ProfileId != profileId)
            throw new InvalidDataException("Snap Tap returned a different onboard profile.");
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
        ArgumentNullException.ThrowIfNull(pairs);
        if (pairs.Count > GetAnalogSnapTapPairLimit(connection))
            throw new ArgumentOutOfRangeException(nameof(pairs), "The device cannot store this many Snap Tap pairs.");
        if (enabled && pairs.Count == 0)
            throw new ArgumentException("Snap Tap requires a pair before it can be enabled.", nameof(pairs));
        var used = new HashSet<byte>();
        foreach (var pair in pairs)
        {
            if (pair.KeyId1 == 0 || pair.KeyId2 == 0 || !used.Add(pair.KeyId1) || !used.Add(pair.KeyId2))
                throw new ArgumentException("Snap Tap pairs require distinct, nonzero keys.", nameof(pairs));
        }
        if (UsesLegacySnapTap(connection))
        {
            var pair = pairs.Count == 0 ? default : pairs[0];
            if (pair.Mode != 0)
                throw new NotSupportedException("This device supports only last-input-priority Snap Tap.");
            return SetKeyboardKillSwitchAsync(connection, profileId, enabled, pair.KeyId1, pair.KeyId2,
                cancellationToken, mirrorActiveSlot);
        }
        return ExecuteKeyboardProfileWriteAsync(connection, profileId, mirrorActiveSlot,
            (profile, token) => ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_keyboard_set_snap_tap",
                    RazerAnalogKeyProtocol.CreateSetAnalogSnapTapRequest(
                        MiddlewareTransactionId, profile, enabled, pairs)),
                token),
            cancellationToken);
    }
}
