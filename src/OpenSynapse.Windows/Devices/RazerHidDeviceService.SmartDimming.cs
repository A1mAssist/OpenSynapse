using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public static bool SupportsSmartDimming(ushort productId) =>
        productId is 0x00CC or 0x00CD;

    public Task<RazerSmartDimmingState> GetSmartDimmingAsync(
        RazerHidDeviceConnection connection,
        byte profileId = 1,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, token => GetSmartDimmingCoreAsync(
            connection, profileId, token), cancellationToken);

    public Task<RazerSmartDimmingState> GetActiveSmartDimmingAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            RequireSmartDimming(connection);
            var profileId = await ReadActiveSmartDimmingProfileIdAsync(connection, token).ConfigureAwait(false);
            return await GetSmartDimmingCoreAsync(connection, profileId, token).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>
    /// Mirrors 00CC/7846: always writes live profile 1, plus the active onboard slot
    /// that corresponds to the selected application profile. Other onboard slots are
    /// left untouched. A failed write or readback restores every slot already changed.
    /// </summary>
    public Task<RazerSmartDimmingState> ApplySmartDimmingAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        RazerSmartDimmingMode mode,
        bool? rollbackEnabled = null,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            RequireSmartDimming(connection);
            if (!Enum.IsDefined(mode))
            {
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown smart dimming mode.");
            }

            var targetId = await ReadActiveSmartDimmingProfileIdAsync(connection, token).ConfigureAwait(false);
            var targets = targetId == 1 ? new byte[] { 1 } : [1, targetId];
            var previous = new Dictionary<byte, RazerSmartDimmingState>();
            foreach (var profileId in targets)
            {
                previous[profileId] = await GetSmartDimmingCoreAsync(connection, profileId, token).ConfigureAwait(false);
            }

            var changed = new List<byte>();
            try
            {
                foreach (var profileId in targets)
                {
                    // Track the slot before the write: a transport or response-parse
                    // failure after the device accepted the command must still roll it back.
                    changed.Add(profileId);
                    var request = RazerSmartDimmingProtocol.CreateSetRequest(
                        MiddlewareTransactionId, profileId, enabled, mode);
                    var response = await ExecuteAsync(connection, new RazerHidRequest(
                        "razer_chroma_misc_set_smart_illumination_control", request), token).ConfigureAwait(false);
                    _ = RazerSmartDimmingProtocol.Parse(response, request);
                    var readback = await GetSmartDimmingCoreAsync(connection, profileId, token).ConfigureAwait(false);
                    if (readback.Mode != mode)
                    {
                        throw new RazerReportMismatchException(
                            $"Smart dimming readback mismatch on profile {profileId}: " +
                            $"requested mode={mode}; read mode={readback.Mode}.");
                    }
                }

                return new RazerSmartDimmingState(targetId, 0, mode);
            }
            catch (Exception error)
            {
                Exception? restoreError = null;
                foreach (var profileId in changed.AsEnumerable().Reverse())
                {
                    try
                    {
                        var snapshot = previous[profileId];
                        var request = RazerSmartDimmingProtocol.CreateSetRequest(
                            MiddlewareTransactionId, profileId, rollbackEnabled ?? enabled, snapshot.Mode);
                        var response = await ExecuteAsync(connection, new RazerHidRequest(
                            "razer_chroma_misc_set_smart_illumination_control", request),
                            CancellationToken.None).ConfigureAwait(false);
                        _ = RazerSmartDimmingProtocol.Parse(response, request);
                        var restored = await GetSmartDimmingCoreAsync(
                            connection, profileId, CancellationToken.None).ConfigureAwait(false);
                        if (restored.Mode != snapshot.Mode)
                        {
                            throw new RazerReportMismatchException(
                                $"Smart dimming rollback readback mismatch on profile {profileId}.");
                        }
                    }
                    catch (Exception rollback)
                    {
                        restoreError = restoreError is null ? rollback : new AggregateException(restoreError, rollback);
                    }
                }

                if (restoreError is not null)
                {
                    throw new IOException(
                        $"Smart dimming apply failed: {error.Message} Restore also failed: {restoreError.Message}",
                        new AggregateException(error, restoreError));
                }

                throw;
            }
        }, cancellationToken);

    private async Task<RazerSmartDimmingState> GetSmartDimmingCoreAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken token)
    {
        RequireSmartDimming(connection);
        var request = RazerSmartDimmingProtocol.CreateGetRequest(MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection, new RazerHidRequest(
            "razer_chroma_misc_get_smart_illumination_control", request), token).ConfigureAwait(false);
        return RazerSmartDimmingProtocol.Parse(response, request);
    }

    private async Task<byte> ReadActiveSmartDimmingProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken token)
    {
        try
        {
            var profileId = await ReadActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
            return profileId == 0 ? (byte)1 : profileId;
        }
        catch (Exception exception) when (
            exception is NotSupportedException or RazerCommandRejectedException)
        {
            return 1;
        }
    }

    private static void RequireSmartDimming(RazerHidDeviceConnection connection)
    {
        RequireReady(connection);
        if (!SupportsSmartDimming(connection.Definition.ProductId))
        {
            throw new NotSupportedException(
                "Smart dimming is supported only on Basilisk V3 Pro 35K 00CC and receiver 00CD.");
        }
    }
}
