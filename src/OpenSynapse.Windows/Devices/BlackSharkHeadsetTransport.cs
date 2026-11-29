using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// HID handles are not seekable. Never use RandomAccess with an offset on these handles;
/// use a write handle with WriteFile or an OVERLAPPED same-handle write.
/// </summary>
internal sealed class BlackSharkHeadsetTransport : IAsyncDisposable
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(1);
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _devicePath;
    private readonly RazerHidHidReportTransport _output = new();
    private volatile bool _disposed;

    internal BlackSharkHeadsetTransport(string devicePath, int inputReportLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _devicePath = devicePath;
        _reader = new HeadsetHidReader(devicePath, Math.Max(inputReportLength, BlackSharkV3ProProtocol.ReportLength));
    }

    internal async Task<BlackSharkV3ProResponse?> SendAsync(
        byte[] report,
        bool expectResponse,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (_reader.Reports.TryRead(out _))
            {
            }

            // AudioValkyrie uses hid.write for this 64-byte channel. HID handles are not
            // seekable, so RandomAccess cannot be used; a separate write handle reaches
            // the vendor OUT endpoint while the read loop keeps the original handle.
            await _output.SendOutputAsync(_devicePath, report, cancellationToken).ConfigureAwait(false);

            if (!expectResponse)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ResponseTimeout);
            try
            {
                while (await _reader.Reports.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                {
                    while (_reader.Reports.TryRead(out var data))
                    {
                        if (BlackSharkV3ProProtocol.IsSuccessfulResponseFor(report, data) &&
                            BlackSharkV3ProProtocol.TryParseResponse(data, out var response))
                        {
                            return response;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            return null;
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
