using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerAccessoryCommandClient : IAsyncDisposable
{
    private readonly HidFeatureExchange _exchange;
    private readonly RazerAccessoryConnection _connection;
    private readonly Action<string>? _diagnostic;
    private int _transactionId = RazerAccessoryProtocol.TransactionMask;

    internal RazerAccessoryCommandClient(
        RazerAccessoryConnection connection,
        Action<string>? diagnostic = null,
        Func<int, byte, IHidFeatureChannel>? open = null)
    {
        _connection = connection;
        _diagnostic = diagnostic;
        _exchange = new(connection.DevicePath, RazerAccessoryProtocol.Exchange,
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, open);
    }

    internal ushort ProductId => _connection.ProductId;
    internal int ReportLength => _connection.ReportLength;
    internal string DevicePath => _connection.DevicePath;

    internal Task<byte[]> QueryAsync(
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken = default) =>
        QueryAsync((byte)arguments.Length, commandClass, commandId, arguments, cancellationToken);

    internal Task<byte[]> QueryAsync(
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken = default) =>
        QueryCoreAsync(CreateRequest(commandClass, commandId, arguments.Span, dataSize), false, cancellationToken);

    internal Task<byte[]> QueryRawAsync(byte[] request, CancellationToken cancellationToken = default) =>
        QueryCoreAsync(request, true, cancellationToken);

    internal byte[] CreateRequest(
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments,
        byte? dataSize = null)
    {
        var transaction = unchecked((byte)(Interlocked.Increment(ref _transactionId) & RazerAccessoryProtocol.TransactionMask));
        return RazerAccessoryProtocol.CreateRequest(
            _connection.ReportLength,
            _connection.ReportId,
            transaction,
            dataSize ?? checked((byte)arguments.Length),
            commandClass,
            commandId,
            arguments);
    }

    internal async Task SendRawAsync(byte[] request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        _diagnostic?.Invoke(
            $"accessory {_connection.ProductId:X4} raw send " +
            $"{request[RazerFeatureReport.CommandClassOffset]:X2}:{request[RazerFeatureReport.CommandIdOffset]:X2} size={request[RazerFeatureReport.DataSizeOffset]} report={request.Length}");
        try
        {
            await _exchange.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException(
                $"Accessory {_connection.ProductId:X4} send {request[RazerFeatureReport.CommandClassOffset]:X2}:{request[RazerFeatureReport.CommandIdOffset]:X2} " +
                $"failed: {exception.Message}",
                exception);
        }
    }

    private async Task<byte[]> QueryCoreAsync(byte[] request, bool raw, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var commandClass = request[RazerFeatureReport.CommandClassOffset];
        var commandId = request[RazerFeatureReport.CommandIdOffset];
        _diagnostic?.Invoke(
            $"accessory {_connection.ProductId:X4} {(raw ? "raw " : "")}command {commandClass:X2}:{commandId:X2} " +
            $"size={request[RazerFeatureReport.DataSizeOffset]} report={request.Length}");
        try
        {
            return await _exchange.QueryAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException(
                $"Accessory {_connection.ProductId:X4} command {commandClass:X2}:{commandId:X2} failed: {exception.Message}",
                exception);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
