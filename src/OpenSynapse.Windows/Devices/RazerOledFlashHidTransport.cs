using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Raw duplex HID endpoint for the BlackWidow 02B3/02B4 OLED flash interface.
/// Unlike the 91-byte feature channel used by OLED settings, this interface receives
/// the 65-byte write ([report id 0, 64-byte command]) and returns a 64-byte response
/// whose first two bytes are [command, status].
/// </summary>
internal sealed class RazerOledFlashTransport : IRazerOledFlashTransport
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(1);
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate;
    private readonly Action<string>? _diagnostic;
    private volatile bool _disposed;
    private DateTimeOffset _lastWrite;

    internal RazerOledFlashTransport(string devicePath, Action<string>? diagnostic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _gate = RazerFeatureTransport.EndpointGate($"OLED flash:{devicePath}");
        _reader = new HeadsetHidReader(devicePath, OledFlashWire.ResponseLength);
        _diagnostic = diagnostic;
        _diagnostic?.Invoke(
            $"OLED flash HID opened: path={RazerFeatureTransport.DescribeDevicePath(devicePath)}");
    }

    public async Task<byte[]?> ExchangeAsync(
        byte[] outputReport,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outputReport);
        ArgumentNullException.ThrowIfNull(isMatch);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (_reader.Reports.TryRead(out _))
            {
            }
            var sinceLast = DateTimeOffset.UtcNow - _lastWrite;
            if (sinceLast < TimeSpan.FromMilliseconds(5))
                await Task.Delay(TimeSpan.FromMilliseconds(5) - sinceLast, cancellationToken)
                    .ConfigureAwait(false);
            _lastWrite = DateTimeOffset.UtcNow;
            await _reader.WriteAsync(outputReport, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ResponseTimeout);
            try
            {
                while (await _reader.Reports.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                {
                    while (_reader.Reports.TryRead(out var data))
                    {
                        if (data.Length >= OledFlashWire.ResponseLength && isMatch(data))
                            return data;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _diagnostic?.Invoke(
                    $"OLED flash HID timeout: tx={Convert.ToHexString(outputReport)}");
                return null;
            }
            throw new IOException("The OLED flash HID input channel closed while awaiting a response.");
        }
        catch (IOException exception)
        {
            _diagnostic?.Invoke($"OLED flash HID exchange failed: {exception.Message}");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _reader.DisposeAsync();
    }
}
