using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Serialises protocol 30 commands for one BLE device, mirroring the middleware's
/// per-device lock, 2 attempts and 30 ms retry delay.
/// </summary>
public sealed class RazerBleSession : IDisposable
{
    private readonly IRazerBleTransport _transport;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _retryDelay;
    private readonly Action<string>? _diagnostic;
    private readonly bool _layla;
    private readonly ushort _productId;
    private readonly string? _instanceId;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<long?> _operationVersion = new();
    private byte _transactionId;

    public RazerBleSession(
        IRazerBleTransport transport,
        TimeSpan? timeout = null,
        TimeSpan? retryDelay = null,
        Action<string>? diagnostic = null,
        bool layla = false,
        ushort productId = 0,
        string? instanceId = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _timeout = timeout ?? TimeSpan.FromMilliseconds(500);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(30);
        _diagnostic = diagnostic;
        _layla = layla;
        _productId = productId;
        _instanceId = instanceId;
    }

    internal long? ConnectionVersion => _transport.ConnectionVersion;
    internal string? InstanceId => _instanceId;

    internal IDisposable EnterOperation(long? connectionVersion = null)
    {
        var previous = _operationVersion.Value;
        var version = previous ?? connectionVersion ?? ConnectionVersion ?? throw new OperationCanceledException("The BLE connection is unavailable.");
        if (connectionVersion.HasValue && version != connectionVersion)
            throw new OperationCanceledException("The BLE connection changed.");
        CheckConnection(version);
        var maintenance = string.IsNullOrWhiteSpace(_instanceId) ? null :
            RazerPeripheralFirmwareMaintenance.EnterOperation(_productId, _instanceId);
        _operationVersion.Value = version;
        return new Operation(this, previous, maintenance);
    }

    private sealed class Operation(RazerBleSession session, long? previous, IDisposable? maintenance) : IDisposable
    {
        public void Dispose()
        {
            session._operationVersion.Value = previous;
            maintenance?.Dispose();
        }
    }

    private void CheckConnection(long version)
    {
        if (ConnectionVersion != version) throw new OperationCanceledException("The BLE connection changed.");
    }

    public async Task<RazerBleResponse> SendAsync(
        Func<byte, byte[]> createFrame,
        string description,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(createFrame);

        using var maintenance = EnterOperation();
        var version = _operationVersion.Value!.Value;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? lastError = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
                }

                CheckConnection(version);
                var frame = createFrame(NextTransactionId());
                CheckConnection(version);
                byte[]? reply;
                try
                {
                    reply = await _transport.ExchangeAsync(frame, _timeout, cancellationToken, version).ConfigureAwait(false);
                }
                catch (IOException exception)
                {
                    CheckConnection(version);
                    lastError = exception.Message;
                    _diagnostic?.Invoke($"ble {description}: {exception.Message}");
                    continue;
                }

                CheckConnection(version);
                if (reply is null)
                {
                    lastError = "timeout";
                    _diagnostic?.Invoke($"ble {description}: no notification");
                    continue;
                }

                RazerBleResponse response;
                try
                {
                    response = _layla ? RazerLaylaProtocol.ParseResponse(reply) : RazerBleProtocol30.ParseResponse(reply);
                }
                catch (InvalidOperationException exception)
                {
                    lastError = exception.Message;
                    _diagnostic?.Invoke($"ble {description}: {exception.Message}");
                    continue;
                }

                if (response.TransactionId != (_layla ? frame[0] : RazerBleProtocol30.Transaction(frame)))
                {
                    lastError = "response transaction mismatch";
                    continue;
                }

                if (response.Status == RazerBleProtocol30.StatusBusy || response.Status == RazerBleProtocol30.StatusFailure)
                {
                    lastError = $"status {response.Status}";
                    _diagnostic?.Invoke($"ble {description}: status {response.Status}, retrying");
                    continue;
                }

                // Protocol 30 can reserve bytes 4..6 instead of echoing a command. Only the
                // matching in-flight request identifies it; never replace an explicit echo.
                if (!_layla && RazerBleProtocol30.HasReservedCommand(reply))
                    return RazerBleProtocol30.WithRequestCommand(response, frame);
                return response;
            }

            throw new InvalidOperationException($"Protocol 30 command '{description}' failed: {lastError}.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _transport.Dispose();
        _gate.Dispose();
    }

    private byte NextTransactionId()
    {
        if (_transactionId > RazerBleProtocol30.MaximumTransactionId)
        {
            _transactionId = 0;
        }

        return _transactionId++;
    }
}
