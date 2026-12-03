using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerMxicHeadsetTransport : IAsyncDisposable
{
    Task SendAsync(byte[] report, CancellationToken cancellationToken);

    Task<byte[]?> QueryAsync(
        byte[] report,
        byte[] expectedHeader,
        CancellationToken cancellationToken);

    Task<byte?> SendAndReadStatusAsync(byte[] report, CancellationToken cancellationToken);
}

/// <summary>
/// HID handles are not seekable. Never use RandomAccess with an offset on these handles;
/// use the shared OVERLAPPED channel for both interrupt reads and writes.
/// </summary>
internal sealed class RazerMxicHeadsetTransport : IRazerMxicHeadsetTransport
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ControlReportTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ControlReportDelay = TimeSpan.FromMilliseconds(5);
    private readonly HeadsetHidReader _reader;
    private readonly SemaphoreSlim _gate;
    private readonly int _inputReportLength;
    private readonly string _devicePath;
    private readonly bool _useControlStatusReport;
    private readonly Action<string>? _diagnostic;
    private volatile bool _disposed;
    private Task? _pendingStatus;

    internal RazerMxicHeadsetTransport(
        string devicePath,
        int inputReportLength,
        bool useControlStatusReport = true,
        Action<string>? diagnostic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _devicePath = devicePath;
        _inputReportLength = Math.Max(inputReportLength, RazerMxicHeadsetProtocol.ReportLength);
        _useControlStatusReport = useControlStatusReport;
        _diagnostic = diagnostic;
        _gate = RazerFeatureTransport.EndpointGate(devicePath);
        _reader = new HeadsetHidReader(devicePath, _inputReportLength);
    }

    public async Task SendAsync(byte[] report, CancellationToken cancellationToken)
    {
        await ExecuteAsync(report, null, null, cancellationToken).ConfigureAwait(false);
    }

    public Task<byte[]?> QueryAsync(
        byte[] report,
        byte[] expectedHeader,
        CancellationToken cancellationToken) =>
        ExecuteAsync(report, expectedHeader, null, cancellationToken);

    public async Task<byte?> SendAndReadStatusAsync(
        byte[] report,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfStatusPending();
            while (_reader.Reports.TryRead(out _))
            {
            }

            await _reader.WriteAsync(report, cancellationToken).ConfigureAwait(false);
            await Task.Delay(ControlReportDelay, cancellationToken).ConfigureAwait(false);
            return await ReadControlStatusAsync(report[0], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Sends a report and returns the first reply that satisfies <paramref name="matches"/>.
    /// Billie's lighting replies use the flat 02/C0 01 01 shape, not the MXIC PI frame.
    /// </summary>
    public Task<byte[]?> QueryRawAsync(
        byte[] report,
        Func<byte[], bool> matches,
        CancellationToken cancellationToken) =>
        ExecuteAsync(report, null, matches, cancellationToken);

    private async Task<byte[]?> ExecuteAsync(
        byte[] report,
        byte[]? expectedHeader,
        Func<byte[], bool>? rawMatches,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfStatusPending();
            // AudioMxicDevice sends the command again when getInputReport returns a
            // non-OK status. The first status after a wireless wake-up can be transient,
            // so a single failed status must not discard the whole read.
            var attempts = expectedHeader is not null &&
                (_useControlStatusReport || report[0] == RazerMxicHeadsetProtocol.MabelT1ReportId) ? 3 : 1;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                while (_reader.Reports.TryRead(out _))
                {
                }

                await _reader.WriteAsync(report, cancellationToken).ConfigureAwait(false);
                _diagnostic?.Invoke($"mxic output attempt={attempt + 1}/{attempts} " +
                    $"path={RazerFeatureTransport.DescribeDevicePath(_devicePath)} " +
                    $"length={report.Length} header={Convert.ToHexString(report.AsSpan(0, Math.Min(16, report.Length)))}");

                if (expectedHeader is null && rawMatches is null)
                {
                    return null;
                }

                if (expectedHeader is not null && _useControlStatusReport)
                {
                    await Task.Delay(ControlReportDelay, cancellationToken).ConfigureAwait(false);
                    var status = await ReadControlStatusAsync(report[0], cancellationToken).ConfigureAwait(false);
                    if (status is not null && status != RazerMxicHeadsetProtocol.StatusOk)
                    {
                        _diagnostic?.Invoke($"mxic control status=0x{status:X2} attempt={attempt + 1}/{attempts}");
                        await Task.Delay(
                                TimeSpan.FromMilliseconds(10 * (attempt + 1)),
                                cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }
                }

                // AudioMxicDevice waits 5 ms between the status report and hid.read. Send a
                // command and then take its payload from the same input stream Synapse uses.
                await Task.Delay(ControlReportDelay, cancellationToken).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(ResponseTimeout);
                var received = 0;
                byte[]? lastResponse = null;
                byte[]? pendingMabelValue = null;
                var mabelRemaining = 0;
                try
                {
                    while (await _reader.Reports.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                    {
                        while (_reader.Reports.TryRead(out var data))
                        {
                            timeout.Token.ThrowIfCancellationRequested();
                            received++;
                            lastResponse = data;
                            if (rawMatches is not null)
                            {
                                if (rawMatches(data))
                                {
                                    return data;
                                }

                                continue;
                            }

                            // The input report id matches the request's, so 0555 stays on 2 and
                            // the Valkyrie T3 family reads its id-7 replies. An empty expected
                            // header selects the protocol40 reply layout.
                            if (expectedHeader is null)
                            {
                                continue;
                            }

                            if (report[0] == RazerMxicHeadsetProtocol.MabelT1ReportId)
                            {
                                // AudioMxicMabelT1 reads a PI frame, then a length-prefixed continuation.
                                if (pendingMabelValue is not null && data.Length >= 3 + mabelRemaining &&
                                    data[0] == report[0] && data[2] == mabelRemaining)
                                    return [.. pendingMabelValue, .. data.AsSpan(3, mabelRemaining)];
                                if (RazerMxicHeadsetProtocol.TryReadMabelT1Value(
                                        data, expectedHeader, out var mabelValue, out var remaining))
                                {
                                    if (remaining == 0) return mabelValue;
                                    pendingMabelValue = mabelValue;
                                    mabelRemaining = remaining;
                                }
                                continue;
                            }

                            if (expectedHeader.Length == 0)
                            {
                                if (RazerProtocol40HeadsetProtocol.TryReadValue(data, report, out var protocol40))
                                {
                                    return protocol40;
                                }
                            }
                            else if (RazerMxicHeadsetProtocol.TryReadValue(
                                data, report[0], expectedHeader, out var value))
                            {
                                return value;
                            }
                        }
                    }

                    throw new IOException("MXIC headset input stream closed.");
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    _diagnostic?.Invoke($"mxic reply timeout attempt={attempt + 1}/{attempts} " +
                        $"reportId={report[0]} received={received} " +
                        $"lastLength={lastResponse?.Length ?? 0} lastHeader=" +
                        (lastResponse is null ? "none" : Convert.ToHexString(
                            lastResponse.AsSpan(0, Math.Min(24, lastResponse.Length)))));
                    if (report[0] != RazerMxicHeadsetProtocol.MabelT1ReportId) return null;
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<byte?> ReadControlStatusAsync(
        byte reportId,
        CancellationToken cancellationToken)
    {
        if (!_useControlStatusReport)
        {
            return null;
        }

        var candidate = new byte[_inputReportLength];
        candidate[0] = reportId;

        // HidD_GetInputReport is a blocking control transfer. Do not run it on the
        // interrupt-read handle: a device that never answers would hold the transport
        // gate forever and leave the card on its reading state. A separate handle and a
        // bounded wait keep a status read optional, just like AudioMxicDevice treats
        // an empty getInputReport result.
        // The caller holds the endpoint gate across the command, status and payload.
        RazerFeatureTransport.ThrowIfNativeCallPending(_devicePath);
        bool succeeded;
        try
        {
            succeeded = await CancellableNativeCall.RunAsync(
                token =>
                {
                    using var handle = NativeMethods.CreateFile(_devicePath, NativeMethods.GenericRead,
                        NativeMethods.FileShareRead | NativeMethods.FileShareWrite, IntPtr.Zero,
                        NativeMethods.OpenExisting, 0, IntPtr.Zero);
                    token.ThrowIfCancellationRequested();
                    return !handle.IsInvalid && NativeMethods.HidD_GetInputReport(handle, candidate, candidate.Length);
                },
                ControlReportTimeout,
                cancellationToken, pending =>
                {
                    _pendingStatus = pending;
                    RazerFeatureTransport.TrackPendingCall(_devicePath, pending);
                }).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            ThrowIfStatusPending();
            return null;
        }

        // HidD_GetInputReport includes the report id before the status byte.
        return succeeded && candidate.Length > 1 ? candidate[1] : null;
    }

    private void ThrowIfStatusPending()
    {
        if (_pendingStatus is not null)
            throw new IOException("MXIC session cannot be reused after an unfinished status call.");
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _reader.DisposeAsync();
    }

    private static class NativeMethods
    {
        internal const uint GenericRead = 0x80000000;
        internal const uint FileShareRead = 0x00000001;
        internal const uint FileShareWrite = 0x00000002;
        internal const uint OpenExisting = 3;

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFile(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_GetInputReport(
            SafeFileHandle handle,
            byte[] reportBuffer,
            int reportBufferLength);
    }
}
