using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerDockAccessoryService : IAsyncDisposable
{
    private readonly RazerAccessoryCommandClient _client;
    private static byte ProfileId => RazerDockAccessoryProtocol.Profile;
    private static byte LedId => RazerDockAccessoryProtocol.Led;
    private int _transactionId = -1;

    internal RazerDockAccessoryService(RazerAccessoryCommandClient client) => _client = client;

    internal ushort ProductId => _client.ProductId;

    internal static async Task<RazerDockAccessoryService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await RazerAccessoryDiscovery.FindAsync(
            productId,
            RazerAccessoryProtocol.ReportLength91,
            diagnostic,
            cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerDockAccessoryService(
                new RazerAccessoryCommandClient(connection, diagnostic));
    }

    internal async Task<RazerDockState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var hasDockSync = false;
        var hasChargingEffect = false;
        var dockSync = false;
        var chargingEffect = false;
        try
        {
            var response = await QueryAsync(
                RazerDockAccessoryProtocol.CreateGetDockSync(
                    ProfileId, LedId, NextTransaction()),
                cancellationToken).ConfigureAwait(false);
            dockSync = RazerDockAccessoryProtocol.ReadDockSync(response, ProfileId, LedId);
            hasDockSync = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"dock sync: {exception.Message}");
        }

        try
        {
            var response = await QueryAsync(
                RazerDockAccessoryProtocol.CreateGetChargingEffect(
                    ProfileId, NextTransaction()),
                cancellationToken).ConfigureAwait(false);
            chargingEffect = RazerDockAccessoryProtocol.ReadEnabled(response);
            hasChargingEffect = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"charging effect: {exception.Message}");
        }

        return new RazerDockState(
            dockSync,
            chargingEffect,
            hasDockSync,
            hasChargingEffect,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    internal async Task SetDockSyncAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await QueryAsync(
            RazerDockAccessoryProtocol.CreateSetDockSync(
                ProfileId, LedId, enabled, NextTransaction()),
            cancellationToken).ConfigureAwait(false);
        var response = await QueryAsync(
            RazerDockAccessoryProtocol.CreateGetDockSync(
                ProfileId, LedId, NextTransaction()),
            cancellationToken).ConfigureAwait(false);
        if (RazerDockAccessoryProtocol.ReadDockSync(response, ProfileId, LedId) != enabled)
        {
            throw new InvalidOperationException("Dock sync readback did not match.");
        }
    }

    internal async Task SetChargingEffectAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await QueryAsync(
            RazerDockAccessoryProtocol.CreateSetChargingEffect(
                ProfileId, enabled, NextTransaction()),
            cancellationToken).ConfigureAwait(false);
        var response = await QueryAsync(
            RazerDockAccessoryProtocol.CreateGetChargingEffect(
                ProfileId, NextTransaction()),
            cancellationToken).ConfigureAwait(false);
        if (RazerDockAccessoryProtocol.ReadEnabled(response) != enabled)
        {
            throw new InvalidOperationException("Dock charging-effect readback did not match.");
        }
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private byte NextTransaction() =>
        RazerDockAccessoryProtocol.Transaction(Interlocked.Increment(ref _transactionId));

    private Task<byte[]> QueryAsync(
        byte[] request,
        CancellationToken cancellationToken) =>
        _client.QueryRawAsync(
            request,
            candidate => RazerAccessoryProtocol.MatchesCommand(
                candidate,
                request[RazerFeatureReport.CommandClassOffset],
                request[RazerFeatureReport.CommandIdOffset]),
            cancellationToken);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
