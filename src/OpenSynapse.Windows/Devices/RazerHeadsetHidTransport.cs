using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerHeadsetHidTransport : IAsyncDisposable
{
    Task<byte[]?> QueryAsync(
        byte[] report,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken);
}

/// <summary>
/// 64-byte HID output/input channel for the AudioValkyrie / AudioBillie family.
/// The caller owns response matching so each protocol can decide which report and
/// header identify its reply. HID handles are not seekable: never use RandomAccess with
/// an offset on them; use a write handle with WriteFile or an OVERLAPPED same-handle write.
/// </summary>
internal sealed class RazerHeadsetHidTransport : IRazerHeadsetHidTransport
{
    private const int ReportLength = 64;
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(1);
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _devicePath;
    private readonly RazerHidHidReportTransport _output = new();
    private volatile bool _disposed;

    internal RazerHeadsetHidTransport(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _devicePath = devicePath;
        _reader = new HeadsetHidReader(devicePath, ReportLength);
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
            while (_reader.Reports.TryRead(out _))
            {
            }

            // AudioValkyrie/Billie bundles use hid.write, not HidD_SetOutputReport.
            // HID handles are not seekable, so a separate write handle is used while the
            // read loop keeps the original synchronous handle.
            await _output.SendOutputAsync(_devicePath, report, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ResponseTimeout);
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
