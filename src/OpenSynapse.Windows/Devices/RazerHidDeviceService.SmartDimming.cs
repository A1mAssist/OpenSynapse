using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerSmartDimmingUpdate(
    RazerSmartDimmingState State,
    bool PreviousEnabled,
    IReadOnlyDictionary<byte, RazerSmartDimmingState> Previous);

public sealed partial class RazerHidDeviceService
{
    public static bool SupportsSmartDimming(ushort productId) =>
        RazerMouseFeatureCatalog.SupportsSmartDimming(productId);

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
    /// Writes the live profile, plus the selected onboard slot only on products
    /// whose task runner persists dimming there. Restores changed slots on failure.
    /// </summary>
    public async Task<RazerSmartDimmingState> ApplySmartDimmingAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        RazerSmartDimmingMode mode,
        bool? rollbackEnabled = null,
        CancellationToken cancellationToken = default) =>
        (await ApplySmartDimmingWithSnapshotAsync(
            connection, enabled, mode, rollbackEnabled ?? enabled, cancellationToken).ConfigureAwait(false)).State;

    public Task<RazerSmartDimmingUpdate> ApplySmartDimmingWithSnapshotAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        RazerSmartDimmingMode mode,
        bool previousEnabled,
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

            var changed = new Dictionary<byte, RazerSmartDimmingState>();
            try
            {
                foreach (var profileId in targets)
                {
                    // Track the slot before the write: a transport or response-parse
                    // failure after the device accepted the command must still roll it back.
                    changed[profileId] = previous[profileId];
                    var request = RazerSmartDimmingProtocol.CreateSetRequest(
                        MiddlewareTransactionId, profileId, enabled, mode);
                    var response = await ExecuteAsync(connection, new RazerHidRequest(
                        RazerFeatureReport.Operations.CatalogName("set_smart_illumination_control"), request), token).ConfigureAwait(false);
                    _ = RazerSmartDimmingProtocol.Parse(response, request);
                    var readback = await GetSmartDimmingCoreAsync(connection, profileId, token).ConfigureAwait(false);
                    if (readback.Mode != mode)
                    {
                        throw new RazerReportMismatchException(
                            $"Smart dimming readback mismatch on profile {profileId}: " +
                            $"requested mode={mode}; read mode={readback.Mode}.");
                    }
                }

                return new RazerSmartDimmingUpdate(
                    new RazerSmartDimmingState(targetId, 0, mode), previousEnabled, previous);
            }
            catch (Exception error)
            {
                try
                {
                    await RestoreSmartDimmingCoreAsync(
                        connection, changed, previousEnabled, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception restoreError)
                {
                    throw new IOException(
                        $"Smart dimming apply failed: {error.Message} Restore also failed: {restoreError.Message}",
                        new AggregateException(error, restoreError));
                }

                throw;
            }
        }, cancellationToken);

    public Task RestoreSmartDimmingAsync(
        RazerHidDeviceConnection connection,
        RazerSmartDimmingUpdate update,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            RequireSmartDimming(connection);
            await RestoreSmartDimmingCoreAsync(
                connection, update.Previous, update.PreviousEnabled, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private async Task RestoreSmartDimmingCoreAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyDictionary<byte, RazerSmartDimmingState> snapshots,
        bool enabled,
        CancellationToken token)
    {
        var errors = new List<Exception>();
        foreach (var (profileId, snapshot) in snapshots.Reverse())
        {
            try
            {
                var request = RazerSmartDimmingProtocol.CreateSetRequest(
                    MiddlewareTransactionId, profileId, enabled, snapshot.Mode);
                var response = await ExecuteAsync(connection, new RazerHidRequest(
                    RazerFeatureReport.Operations.CatalogName("set_smart_illumination_control"), request), token).ConfigureAwait(false);
                _ = RazerSmartDimmingProtocol.Parse(response, request);
                var restored = await GetSmartDimmingCoreAsync(connection, profileId, token).ConfigureAwait(false);
                if (restored.Mode != snapshot.Mode)
                    throw new RazerReportMismatchException(
                        $"Smart dimming rollback readback mismatch on profile {profileId}.");
            }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) throw new AggregateException("Could not restore smart dimming settings.", errors);
    }

    private async Task<RazerSmartDimmingState> GetSmartDimmingCoreAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken token)
    {
        RequireSmartDimming(connection);
        var request = RazerSmartDimmingProtocol.CreateGetRequest(MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection, new RazerHidRequest(
            RazerFeatureReport.Operations.CatalogName("get_smart_illumination_control"), request), token).ConfigureAwait(false);
        return RazerSmartDimmingProtocol.Parse(response, request);
    }

    private async Task<byte> ReadActiveSmartDimmingProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken token)
    {
        if (RazerMouseFeatureCatalog.UsesLiveOnlySmartDimming(connection.Definition.ProductId) ||
            SingleOnboardProfileProducts.Contains(connection.Definition.ProductId))
            return 1;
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
                $"Smart dimming is not declared for mouse 1532:{connection.Definition.ProductId:X4}.");
        }
    }
}
