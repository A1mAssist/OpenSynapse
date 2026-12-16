using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerHeadsetHidTransport : IAsyncDisposable
{
    Task<byte[]?> QueryAsync(
        byte[] report,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken);

    Task SendAsync(byte[] report, CancellationToken cancellationToken);
}

/// <summary>
/// 64-byte HID output/input channel for the AudioValkyrie / AudioBillie family.
/// The caller owns response matching so each protocol can decide which report and
/// header identify its reply. HID handles are not seekable: never use RandomAccess with
/// an offset on them; reads and writes use the same OVERLAPPED handle, as in node-rz-hid.
/// </summary>
internal sealed class RazerHeadsetHidTransport : IRazerHeadsetHidTransport
{
    private const int ReportLength = 64;
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(1);
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate;
    private readonly Action<string>? _diagnostic;
    private volatile bool _disposed;

    internal RazerHeadsetHidTransport(string devicePath, Action<string>? diagnostic = null, int inputReportLength = ReportLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _gate = RazerFeatureTransport.EndpointGate(devicePath);
        _reader = new HeadsetHidReader(devicePath, Math.Max(inputReportLength, ReportLength));
        _diagnostic = diagnostic;
        _diagnostic?.Invoke($"Headset HID opened: duplex=overlapped inputLength={Math.Max(inputReportLength, ReportLength)} path={devicePath}");
    }

    public async Task<byte[]?> QueryAsync(
        byte[] report,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(isMatch);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // The Billie/Valkyrie sender leaves at least 10 ms between commands.
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            while (_reader.Reports.TryRead(out _))
            {
            }

            await _reader.WriteAsync(report, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ResponseTimeout);
            var rejected = 0;
            try
            {
                while (await _reader.Reports.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                {
                    while (_reader.Reports.TryRead(out var data))
                    {
                        if (data.Length >= ReportLength && isMatch(data))
                        {
                            return data;
                        }

                        if (++rejected <= 3)
                            _diagnostic?.Invoke($"Headset HID rejected response: tx={Convert.ToHexString(report)} rx={Convert.ToHexString(data)}");
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _diagnostic?.Invoke($"Headset HID timeout: tx={Convert.ToHexString(report)} rejected={rejected}");
                return null;
            }

            throw new IOException("The headset HID input channel closed while awaiting a response.");
        }
        catch (IOException exception)
        {
            _diagnostic?.Invoke($"Headset HID query failed: {exception.Message}");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SendAsync(byte[] report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            while (_reader.Reports.TryRead(out _))
            {
            }

            await _reader.WriteAsync(report, cancellationToken).ConfigureAwait(false);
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
