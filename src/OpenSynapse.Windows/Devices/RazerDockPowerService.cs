using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerDockPowerService : IAsyncDisposable
{
    private readonly RazerAccessoryCommandClient _client;

    internal RazerDockPowerService(RazerAccessoryCommandClient client) => _client = client;

    internal static async Task<RazerDockPowerService?> ConnectAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await RazerAccessoryDiscovery.FindAsync(
            RazerDockPowerProtocol.ProductId,
            RazerAccessoryProtocol.ReportLength91,
            diagnostic,
            cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerDockPowerService(
                new RazerAccessoryCommandClient(connection, diagnostic));
    }

    internal async Task<RazerDockPowerState> ReadAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var hasChargeLimiter = false;
        var chargeLimiterEnabled = false;
        var chargeLimit = 80;
        var hasAutoSleep = false;
        var autoSleepEnabled = false;

        try
        {
            var response = await _client.QueryAsync(
                RazerDockPowerProtocol.GetChargeLimiter.Class,
                RazerDockPowerProtocol.GetChargeLimiter.Id,
                ReadOnlyMemory<byte>.Empty,
                cancellationToken).ConfigureAwait(false);
            if (!RazerDockPowerProtocol.TryReadChargeLimiter(
                    response, out chargeLimiterEnabled, out chargeLimit))
            {
                throw new InvalidDataException("Dock charge-limiter reply is invalid.");
            }
            hasChargeLimiter = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"charge limiter: {exception.Message}");
        }

        try
        {
            var response = await _client.QueryAsync(
                RazerDockPowerProtocol.GetAutoSleep.Class,
                RazerDockPowerProtocol.GetAutoSleep.Id,
                new byte[] { RazerDockPowerProtocol.Profile },
                cancellationToken).ConfigureAwait(false);
            if (!RazerDockPowerProtocol.TryReadAutoSleep(response, out autoSleepEnabled))
            {
                throw new InvalidDataException("Dock auto-sleep reply is invalid.");
            }
            hasAutoSleep = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"auto sleep: {exception.Message}");
        }

        return new RazerDockPowerState(
            hasChargeLimiter,
            chargeLimiterEnabled,
            chargeLimit,
            hasAutoSleep,
            autoSleepEnabled,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    internal Task SetChargeLimiterAsync(
        bool enabled,
        int value,
        CancellationToken cancellationToken = default)
    {
        if (value is < 50 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        return _client.QueryAsync(
            RazerDockPowerProtocol.SetChargeLimiter.Class,
            RazerDockPowerProtocol.SetChargeLimiter.Id,
            RazerMouseExtrasWire.ChargePayload((byte)value, enabled),
            cancellationToken);
    }

    internal Task SetAutoSleepAsync(
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _client.QueryAsync(
            RazerDockPowerProtocol.SetAutoSleep.Class,
            RazerDockPowerProtocol.SetAutoSleep.Id,
            RazerMouseExtrasWire.Pair.Payload(RazerDockPowerProtocol.Profile, enabled ? (byte)1 : (byte)0),
            cancellationToken);

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            TimeoutException or System.Runtime.InteropServices.COMException;
}
