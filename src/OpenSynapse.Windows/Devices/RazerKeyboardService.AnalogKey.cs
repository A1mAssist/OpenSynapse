using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService
{
    /// <summary>
    /// The 02D0 bundle is the only protocol-25 keyboard whose per-key Rapid Trigger,
    /// bottom dead-zone presets and multi-pair Snap Tap path has been verified here.
    /// </summary>
    public bool SupportsVerifiedAnalogSettings =>
        RazerProductAliases.Canonical(_productId) == 0x02D0;

    private void RequireAnalogSettings()
    {
        if (!SupportsVerifiedAnalogSettings)
        {
            throw new NotSupportedException(
                "Analog Rapid Trigger and Snap Tap are enabled only for Huntsman V3 Pro Tenkeyless 8KHz (02D0).");
        }
    }

    public async Task<RazerAnalogKeyRapidTriggerTable> GetAnalogKeyRapidTriggersAsync(
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        ArgumentNullException.ThrowIfNull(keyIds);
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyRapidTriggerRequest(
            NextTransactionId(), 0x00, profile, keyIds);
        var response = await QueryPreparedAsync(request, "analog rapid trigger 02:9A", cancellationToken)
            .ConfigureAwait(false);
        var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyRapidTriggers(response);
        if (table.DataType != 0 || table.ClassId != profile)
            throw new InvalidDataException("Rapid Trigger readback returned a different profile.");
        return table;
    }

    public async Task SetAnalogKeyRapidTriggersAsync(
        IReadOnlyList<RazerAnalogRapidTrigger> settings,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        ArgumentNullException.ThrowIfNull(settings);
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyRapidTriggerRequest(
            NextTransactionId(), 0x00, profile, settings);
        await QueryPreparedAsync(request, "analog rapid trigger 02:1A", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RazerAnalogKeyContinuousRapidTrigger> GetAnalogKeyContinuousRapidTriggerAsync(
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyContinuousRapidTriggerRequest(
            NextTransactionId(), profile);
        var response = await QueryPreparedAsync(request, "analog continuous rapid trigger 02:A0", cancellationToken)
            .ConfigureAwait(false);
        var state = RazerAnalogKeyProtocol.ParseAnalogKeyContinuousRapidTrigger(response);
        if (state.ClassId != profile)
            throw new InvalidDataException("Continuous Rapid Trigger readback returned a different profile.");
        return state;
    }

    public async Task SetAnalogKeyContinuousRapidTriggerAsync(
        bool enabled,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateSetAnalogKeyContinuousRapidTriggerRequest(
            NextTransactionId(), profile, enabled);
        await QueryPreparedAsync(request, "analog continuous rapid trigger 02:20", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RazerAnalogKeyBottomDeadZone> GetAnalogKeyBottomDeadZoneAsync(
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyBottomDeadZoneRequest(
            NextTransactionId(), profile);
        var response = await QueryPreparedAsync(request, "analog bottom dead-zone 02:A8", cancellationToken)
            .ConfigureAwait(false);
        var state = RazerAnalogKeyProtocol.ParseAnalogKeyBottomDeadZone(response);
        if (state.ClassId != profile)
            throw new InvalidDataException("Bottom dead-zone readback returned a different profile.");
        return state;
    }

    public async Task SetAnalogKeyBottomDeadZoneAsync(
        byte value,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        if (value is not (0x03 or 0x05 or 0x08))
            throw new ArgumentOutOfRangeException(nameof(value), "02D0 uses the responsive/medium/stable presets.");
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateSetAnalogKeyBottomDeadZoneRequest(
            NextTransactionId(), profile, value);
        await QueryPreparedAsync(request, "analog bottom dead-zone 02:28", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RazerAnalogSnapTapState> GetAnalogSnapTapAsync(
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogSnapTapRequest(
            NextTransactionId(), profile);
        var response = await QueryPreparedAsync(request, "analog Snap Tap 02:A7", cancellationToken)
            .ConfigureAwait(false);
        var state = RazerAnalogKeyProtocol.ParseAnalogSnapTap(response);
        if (state.ProfileId != profile)
            throw new InvalidDataException("Snap Tap readback returned a different profile.");
        var used = new HashSet<byte>();
        foreach (var pair in state.Pairs)
        {
            if (pair.Mode > 4 || pair.KeyId1 == 0 || pair.KeyId2 == 0 ||
                pair.KeyId1 == pair.KeyId2 || !used.Add(pair.KeyId1) || !used.Add(pair.KeyId2))
                throw new InvalidDataException("Snap Tap readback returned malformed keys or mode.");
        }
        return state;
    }

    public async Task SetAnalogSnapTapAsync(
        bool enabled,
        IReadOnlyList<RazerAnalogSnapTapPair> pairs,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        ArgumentNullException.ThrowIfNull(pairs);
        if (pairs.Count > RazerAnalogKeyProtocol.MaxSnapTapPairs)
            throw new ArgumentOutOfRangeException(nameof(pairs), "02D0 stores at most four Snap Tap pairs.");
        if (enabled && pairs.Count == 0)
            throw new ArgumentException("Snap Tap requires a pair before it can be enabled.", nameof(pairs));
        var used = new HashSet<byte>();
        foreach (var pair in pairs)
        {
            if (pair.KeyId1 == 0 || pair.KeyId2 == 0 || pair.KeyId1 == pair.KeyId2 ||
                !used.Add(pair.KeyId1) || !used.Add(pair.KeyId2))
                throw new ArgumentException("Snap Tap pairs require distinct, nonzero keys.", nameof(pairs));
            if (pair.Mode > 4)
                throw new ArgumentOutOfRangeException(nameof(pairs), "02D0 supports Snap Tap modes 0 through 4.");
        }
        var profile = profileId is { } requested && requested != 0
            ? requested
            : await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateSetAnalogSnapTapRequest(
            NextTransactionId(), profile, enabled, pairs);
        await QueryPreparedAsync(request, "analog Snap Tap 02:27", cancellationToken)
            .ConfigureAwait(false);
    }
}
