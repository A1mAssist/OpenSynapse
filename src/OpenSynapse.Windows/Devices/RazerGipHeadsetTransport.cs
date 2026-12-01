using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerGipHeadsetTransport : IAsyncDisposable
{
    Task<byte[]> QueryAsync(
        byte[] frame, Func<byte[], bool> matches, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// HID adapter for collections that expose the GIP payload as report id 0x0F.
/// Native Xbox controllers use WindowsGipHeadsetEndpoint instead.
/// The transport only moves frames; retry and status handling live in the protocol service.
/// </summary>
internal sealed class RazerGipHeadsetTransport : IRazerGipHeadsetTransport
{
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate;
    private readonly int _prefixLength;
    private readonly int _inputLength;
    private volatile bool _disposed;

    internal RazerGipHeadsetTransport(string devicePath, int outputReportByteLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        // Windows counts the report id in OutputReportByteLength. A 60-byte
        // descriptor means the collection has a single implicit report instead.
        _prefixLength = outputReportByteLength >= RazerGipHeadsetProtocol.FrameLength + 1 ? 1 : 0;
        _inputLength = RazerGipHeadsetProtocol.FrameLength + _prefixLength;

        _gate = RazerFeatureTransport.EndpointGate(devicePath);
        _reader = new HeadsetHidReader(devicePath, _inputLength);
    }

    public async Task<byte[]> QueryAsync(
        byte[] frame,
        Func<byte[], bool> matches,
        TimeSpan timeout,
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

            await _reader.WriteAsync(WithReportId(frame), cancellationToken)
                .ConfigureAwait(false);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            try
            {
                while (await _reader.Reports.WaitToReadAsync(deadline.Token).ConfigureAwait(false))
                {
                    while (_reader.Reports.TryRead(out var report))
                    {
                        if (report.Length < _inputLength ||
                            (_prefixLength > 0 && report[0] != RazerGipHeadsetProtocol.ReportId))
                        {
                            continue;
                        }

                        var reply = report.AsSpan(_prefixLength, RazerGipHeadsetProtocol.FrameLength).ToArray();
                        if (matches(reply))
                        {
                            return reply;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("GIP command did not answer before the deadline.");
            }

            throw new IOException("GIP headset input stream closed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (_reader.Reports.TryRead(out _))
            {
            }

            await _reader.WriteAsync(WithReportId(frame), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private byte[] WithReportId(byte[] frame)
    {
        if (_prefixLength == 0)
        {
            return frame;
        }

        var report = new byte[frame.Length + 1];
        report[0] = RazerGipHeadsetProtocol.ReportId;
        frame.CopyTo(report, 1);
        return report;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _reader.DisposeAsync();
    }
}
