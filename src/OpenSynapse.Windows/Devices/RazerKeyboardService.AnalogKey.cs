using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService
{
    // A shared layout alone is insufficient: the older HID keyboards have their own protocol.
    public static AnalogKeyboardLayout? GetTriggerLayout(ushort productId) =>
        IsSupported(productId) && AnalogKeyboardLayouts.TryGetSnapTap(productId, out var layout) &&
        RazerHidDeviceCatalog.BuiltIn.Find(0x1532, productId) is null
            ? layout : null;

    public static AnalogKeyboardLayout? GetAnalogLayout(ushort productId) =>
        RazerAnalogActuationCatalog.IsSupported(productId) ? GetTriggerLayout(productId) : null;

    public bool SupportsVerifiedAnalogSettings => GetAnalogLayout(_requestedProductId) is not null;

    private AnalogKeyboardLayout RequireAnalogSettings() => GetAnalogLayout(_requestedProductId) ??
        throw new NotSupportedException($"No verified analog keyboard controls for PID {_productId:X4}.");

    private AnalogKeyboardLayout RequireSnapTap() => GetTriggerLayout(_requestedProductId) ??
        throw new NotSupportedException($"No verified Snap Tap controls for PID {_requestedProductId:X4}.");

    private Task<byte> AnalogProfileAsync(byte? profileId, CancellationToken token) => profileId switch
    {
        null or 1 when _productId == 0x02E3 => Task.FromResult((byte)1),
        _ when _productId == 0x02E3 => throw new ArgumentOutOfRangeException(nameof(profileId)),
        null => ResolveActiveProfileIdAsync(token),
        0 => throw new ArgumentOutOfRangeException(nameof(profileId)),
        _ => Task.FromResult(profileId.Value),
    };

    private static void ValidateRapidKeys(AnalogKeyboardLayout layout, IReadOnlyList<byte> ids)
    {
        if (ids.Count == 0 || ids.Distinct().Count() != ids.Count ||
            ids.Any(id => !layout.Keys.Any(key => key.KeyId == id)))
            throw new ArgumentException("Rapid Trigger requires distinct keys on this keyboard.", nameof(ids));
    }

    public async Task<RazerAnalogKeyRapidTriggerTable> GetAnalogKeyRapidTriggersAsync(
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        ArgumentNullException.ThrowIfNull(keyIds);
        ValidateRapidKeys(RequireAnalogSettings(), keyIds);
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyRapidTriggerRequest(
            NextTransactionId(), 0x00, profile, keyIds);
        var response = await QueryPreparedAsync(request, "analog rapid trigger 02:9A", cancellationToken)
            .ConfigureAwait(false);
        var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyRapidTriggers(response);
        if (table.DataType != 0 || table.ClassId != profile)
            throw new InvalidDataException("Rapid Trigger readback returned a different profile.");
        if (table.Entries.Count != keyIds.Count || !table.Entries.Select(entry => entry.KeyId).ToHashSet().SetEquals(keyIds))
            throw new InvalidDataException("Rapid Trigger readback returned a different key set.");
        var max = RazerAnalogActuationCatalog.MaximumThreshold(_productId);
        if (table.Entries.Any(entry => entry.UpSensitivity > max || entry.DownSensitivity > max))
            throw new InvalidDataException("Rapid Trigger readback exceeds the switch travel.");
        return table;
    }

    public async Task SetAnalogKeyRapidTriggersAsync(
        IReadOnlyList<RazerAnalogRapidTrigger> settings,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateRapidKeys(RequireAnalogSettings(), settings.Select(entry => entry.KeyId).ToArray());
        var max = RazerAnalogActuationCatalog.MaximumThreshold(_productId);
        if (settings.Any(entry => entry.UpSensitivity > max || entry.DownSensitivity > max))
            throw new ArgumentOutOfRangeException(nameof(settings), "Rapid Trigger exceeds the switch travel.");
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyRapidTriggerRequest(
            NextTransactionId(), 0x00, profile, settings);
        EnsureWritableProfile(profile);
        await QueryPreparedAsync(request, "analog rapid trigger 02:1A", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RazerAnalogKeyContinuousRapidTrigger> GetAnalogKeyContinuousRapidTriggerAsync(
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        RequireAnalogSettings();
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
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
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        EnsureWritableProfile(profile);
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
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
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
        if (!RequireAnalogSettings().BottomDeadZonePresets.Contains(value))
            throw new ArgumentOutOfRangeException(nameof(value), "Unknown bottom dead-zone preset for this keyboard.");
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        EnsureWritableProfile(profile);
        var request = RazerAnalogKeyProtocol.CreateSetAnalogKeyBottomDeadZoneRequest(
            NextTransactionId(), profile, value);
        await QueryPreparedAsync(request, "analog bottom dead-zone 02:28", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RazerAnalogSnapTapState> GetAnalogSnapTapAsync(
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        var layout = RequireSnapTap();
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogSnapTapRequest(
            NextTransactionId(), profile);
        var response = await QueryPreparedAsync(request, "analog Snap Tap 02:A7", cancellationToken)
            .ConfigureAwait(false);
        var state = RazerAnalogKeyProtocol.ParseAnalogSnapTap(response);
        RazerAnalogKeyProtocol.ValidateSnapTapReply(layout, profile, state);
        return state;
    }

    public async Task SetAnalogSnapTapAsync(
        bool enabled,
        IReadOnlyList<RazerAnalogSnapTapPair> pairs,
        CancellationToken cancellationToken = default,
        byte? profileId = null)
    {
        var layout = RequireSnapTap();
        RazerAnalogKeyProtocol.ValidateSnapTap(layout, enabled, pairs);
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        EnsureWritableProfile(profile);
        var request = RazerAnalogKeyProtocol.CreateSetAnalogSnapTapRequest(
            NextTransactionId(), profile, enabled, pairs);
        await QueryPreparedAsync(request, "analog Snap Tap 02:27", cancellationToken)
            .ConfigureAwait(false);
    }
}
