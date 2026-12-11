using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerBleDeviceService
{
    private byte? _activeDpiProfileId;

    /// <summary>Last resolved DPI target, overridden by an explicitly selected onboard profile.</summary>
    public byte DpiProfileId => _mappingSessionProfile.Value ?? _requestedMappingProfile ?? _activeDpiProfileId ?? 1;

    public async Task<byte> ResolveDpiProfileIdAsync(CancellationToken cancellationToken = default)
    {
        var selected = _mappingSessionProfile.Value ?? _requestedMappingProfile;
        if (selected is { } profileId)
        {
            ValidateDpiProfile(profileId);
            return profileId;
        }

        var response = await _session.SendAsync(RazerBleProtocol30.CreateGetActiveProfileId,
            "get dpi profile", cancellationToken).ConfigureAwait(false);
        // Single-profile firmware can omit OBM discovery; Synapse's DPI task runner uses profile 1.
        if (response.IsUnsupported) return (_activeDpiProfileId = 1).Value;
        EnsureSuccess(response, "get dpi profile");
        var active = RazerBleProtocol30.ReadActiveProfileId(response);
        if (active == 0)
            throw new InvalidOperationException("The BLE device returned an invalid DPI onboard profile.");
        _activeDpiProfileId = active;
        return active;
    }

    public async Task<(int X, int Y, int Z)> ReadDpiAsync(CancellationToken cancellationToken = default) =>
        await ReadDpiAsync(await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<(int X, int Y, int Z)> ReadDpiAsync(byte profileId, CancellationToken cancellationToken = default)
    {
        ValidateDpiProfile(profileId);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpi(transaction, profileId),
            "get dpi", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "get dpi");
        return RazerBleProtocol30.ReadDpi(response);
    }

    public async Task<(int X, int Y)> SetDpiAsync(int x, int y, CancellationToken cancellationToken = default) =>
        await SetDpiAsync(x, y, await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<(int X, int Y)> SetDpiAsync(int x, int y, byte profileId,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        ValidateDpiProfile(profileId);
        _ = RazerBleProtocol30.CreateSetDpi(0, x, y, profileId);
        var current = await ReadDpiAsync(profileId, cancellationToken).ConfigureAwait(false);
        try
        {
            var response = await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateSetDpi(transaction, x, y, profileId),
                "set dpi", cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response, "set dpi");
            var applied = await ReadDpiAsync(profileId, cancellationToken).ConfigureAwait(false);
            if (applied.X == x && applied.Y == y) return (applied.X, applied.Y);
            throw new InvalidOperationException($"The device kept {applied.X}x{applied.Y} instead of {x}x{y}.");
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"ble dpi failed: {exception.Message}; restoring profile {profileId}");
            try
            {
                var restored = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetDpi(transaction, current.X, current.Y, profileId),
                    "restore dpi", CancellationToken.None).ConfigureAwait(false);
                EnsureSuccess(restored, "restore dpi");
            }
            catch (Exception restoreException)
            {
                throw new IOException("The BLE DPI write failed and the previous DPI could not be restored.",
                    new AggregateException(exception, restoreException));
            }
            if (exception is OperationCanceledException or NotSupportedException) throw;
            throw new InvalidOperationException(
                $"{exception.Message} The previous DPI was restored.", exception);
        }
    }

    public async Task<RazerBleDpiStages> ReadDpiStagesAsync(CancellationToken cancellationToken = default) =>
        await ReadDpiStagesAsync(await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<RazerBleDpiStages> ReadDpiStagesAsync(byte profileId,
        CancellationToken cancellationToken = default)
    {
        ValidateDpiProfile(profileId);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpiStages(transaction, profileId),
            "get dpi stages", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "get dpi stages");
        return RazerBleProtocol30.ReadDpiStages(response);
    }

    public async Task<RazerBleDpiStages> SetDpiStagesAsync(RazerBleDpiStages state,
        CancellationToken cancellationToken = default) =>
        await SetDpiStagesAsync(state, await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<RazerBleDpiStages> SetDpiStagesAsync(RazerBleDpiStages state, byte profileId,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        ValidateDpiProfile(profileId);
        ArgumentNullException.ThrowIfNull(state);
        state = state with { Stages = state.Stages.ToArray() };
        _ = RazerBleProtocol30.CreateSetDpiStages(0, profileId, state);
        var current = await ReadDpiStagesAsync(profileId, cancellationToken).ConfigureAwait(false);
        try
        {
            var response = await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateSetDpiStages(transaction, profileId, state),
                "set dpi stages", cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response, "set dpi stages");
            var applied = await ReadDpiStagesAsync(profileId, cancellationToken).ConfigureAwait(false);
            if (DpiStagesEqual(applied, state)) return applied;
            throw new InvalidOperationException("The device kept a different DPI stage table.");
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"ble dpi stages failed: {exception.Message}; restoring profile {profileId}");
            try
            {
                var restored = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetDpiStages(transaction, profileId, current),
                    "restore dpi stages", CancellationToken.None).ConfigureAwait(false);
                EnsureSuccess(restored, "restore dpi stages");
            }
            catch (Exception restoreException)
            {
                throw new IOException("The BLE DPI stage write failed and the previous stages could not be restored.",
                    new AggregateException(exception, restoreException));
            }
            if (exception is OperationCanceledException or NotSupportedException) throw;
            throw new InvalidOperationException(
                $"{exception.Message} The previous stages were restored.", exception);
        }
    }

    private static void ValidateDpiProfile(byte profileId)
    {
        if (profileId == 0)
            throw new ArgumentOutOfRangeException(nameof(profileId), "DPI requires an onboard profile.");
    }
}
