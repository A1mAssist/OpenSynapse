using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public interface IRazerFeatureTransport
{
    Task<byte[]> QueryAsync(
        string devicePath,
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false);

    Task<byte[]> QueryPreparedAsync(
        string devicePath,
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false) =>
        throw new NotSupportedException("This transport does not support prepared feature requests.");

    async Task<byte[]> QueryPreparedForProductAsync(
        string devicePath,
        ushort logicalProductId,
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false) =>
        await QueryPreparedAsync(
            devicePath, request, deviceWait, cancellationToken, allowRemainingPacketsMismatch)
            .ConfigureAwait(false);

    Task<IRazerFeatureSession> OpenSessionAsync(
        string devicePath,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("This transport does not support persistent HID sessions.");

    Task<IRazerFeatureSession> OpenSessionForProductAsync(
        string devicePath,
        ushort logicalProductId,
        CancellationToken cancellationToken) =>
        OpenSessionAsync(devicePath, cancellationToken);

    async Task SendBatchAsync(
        string devicePath,
        IReadOnlyList<byte[]> requests,
        TimeSpan rowDelay,
        CancellationToken cancellationToken)
    {
        foreach (var request in requests)
        {
            await QueryAsync(
                devicePath,
                request[Frame.TransactionOffset],
                request[DataSizeOffset],
                request[CommandClassOffset],
                request[CommandIdOffset],
                request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[DataSizeOffset]),
                rowDelay,
                cancellationToken).ConfigureAwait(false);
        }
    }
}
public interface IRazerFeatureSession : IAsyncDisposable
{
    byte NextTransactionId();

    Task SendAsync(ReadOnlyMemory<byte> request, CancellationToken cancellationToken);

    async Task SendBatchAsync(
        IReadOnlyList<byte[]> requests,
        TimeSpan rowDelay,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        foreach (var request in requests)
        {
            await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (rowDelay > TimeSpan.Zero)
            {
                await Task.Delay(rowDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    Task<byte[]> QueryAsync(
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        TimeSpan deviceWait,
        byte responseReportId,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false);

    /// <summary>
    /// Uses a prebuilt report in a bounded native operation. Batch frame pumps
    /// use one worker for the whole frame instead of a thread-pool hop per row.
    /// </summary>
    Task<byte[]> QueryPreparedFastAsync(
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        byte responseReportId,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false)
    {
        if (request.Length != RazerFeatureReport.Length)
        {
            throw new ArgumentException("A Razer feature report must be 91 bytes.", nameof(request));
        }

        var report = request.Span;
        return QueryAsync(
            report[Frame.TransactionOffset],
            report[DataSizeOffset],
            report[CommandClassOffset],
            report[CommandIdOffset],
            request.Slice(RazerFeatureReport.ArgumentsOffset, report[DataSizeOffset]),
            deviceWait,
            responseReportId,
            cancellationToken,
            allowRemainingPacketsMismatch);
    }

    /// <summary>
    /// Writes a frame's reports without waiting for every intermediate acknowledgement.
    /// The final report is queried normally, which also drains any replies the device kept.
    /// </summary>
    Task SendBatchFastAsync(
        IReadOnlyList<byte[]> requests,
        TimeSpan deviceWait,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            throw new ArgumentException("The HID report batch cannot be empty.", nameof(requests));
        }

        async Task SendAsync()
        {
            foreach (var request in requests)
            {
                await QueryAsync(
                    request[Frame.TransactionOffset],
                    request[DataSizeOffset],
                    request[CommandClassOffset],
                    request[CommandIdOffset],
                    request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[DataSizeOffset]),
                    deviceWait,
                    request[0],
                    cancellationToken,
                    allowRemainingPacketsMismatch: true).ConfigureAwait(false);
            }
        }

        return SendAsync();
    }
}

internal sealed class RazerCommandRejectedException(string message) : InvalidOperationException(message);

// Only a matching 0x05 reply proves the command is unsupported, not a rejected parameter (0x03).
internal sealed class RazerCommandUnsupportedException(string message) : NotSupportedException(message);

/// <summary>
/// The device stayed silent for one command across the whole retry budget. Callers treat
/// this as a capability the firmware does not answer rather than a transport failure,
/// because a disconnected endpoint fails every command on its path, not just one.
/// </summary>
internal sealed class RazerDeviceTimeoutException(
    string message, bool retryableBusy = false, bool wirelessLinkDown = false,
    bool requiresSessionReopen = false) : InvalidOperationException(message)
{
    public bool IsRetryableBusy { get; } = retryableBusy;
    public bool RequiresSessionReopen { get; } = requiresSessionReopen;
    // The receiver reported no radio link: the device is asleep or switched off, not broken.
    public bool WirelessLinkDown { get; } = wirelessLinkDown;
}

/// <summary>A reply did not match the request's transaction id, command, length or checksum.</summary>
internal sealed class RazerReportMismatchException(string message) : InvalidOperationException(message);

internal sealed class RazerHidReadPendingException() : IOException(
    "The previous HID operation is still unwinding; retry after it completes.");

/// <summary>
/// Another process is continuously overwriting the shared HID feature report with
/// lighting frames, so this request's reply never survives long enough to be read.
/// </summary>
public sealed class RazerEndpointContentionException(string message) : InvalidOperationException(message)
{
    internal const string LightingConflict = "The HID feature channel is being overwritten by another lighting process.";

    // Discovery and per-capability diagnostics retain the message, not the exception.
    internal static bool IsLightingConflict(string? detail) =>
        detail?.Contains(LightingConflict, StringComparison.Ordinal) == true;
}

internal enum RazerResponseMatch
{
    Matched,
    BusyReceipt,
    Mismatched,
}

public sealed partial class RazerFeatureTransport : IRazerFeatureTransport
{
    private readonly LocalDiagnosticLog? _diagnosticLog;
    private static readonly ConcurrentDictionary<string, int[]> _dedicatedSequences =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int[]> _transactionSequences =
        new(StringComparer.OrdinalIgnoreCase);

    public RazerFeatureTransport(LocalDiagnosticLog? diagnosticLog = null)
    {
        _diagnosticLog = diagnosticLog;
    }

    public Task<byte[]> QueryAsync(
        string devicePath,
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false)
    {
        var request = RazerFeatureReport.CreateRequest(transactionId, dataSize, commandClass, commandId, arguments.Span);
        return ExecuteAsync(
            devicePath,
            request,
            deviceWait,
            responseReportId: 0,
            cancellationToken,
            allowRemainingPacketsMismatch);
    }

    public Task<IRazerFeatureSession> OpenSessionAsync(
        string devicePath,
        CancellationToken cancellationToken) =>
        OpenSessionCoreAsync(devicePath, null, cancellationToken);

    public Task<IRazerFeatureSession> OpenSessionForProductAsync(
        string devicePath,
        ushort logicalProductId,
        CancellationToken cancellationToken) =>
        OpenSessionCoreAsync(devicePath, logicalProductId, cancellationToken);

    private async Task<IRazerFeatureSession> OpenSessionCoreAsync(
        string devicePath,
        ushort? logicalProductId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
        ThrowIfNativeCallPending(devicePath);
        var handle = await HidFeaturePipeline.OpenHandleAsync(devicePath, cancellationToken).ConfigureAwait(false);
        var gate = HidEndpointGate.For(devicePath);
        return new RazerFeatureSession(handle, gate, devicePath, logicalProductId,
            diagnostic: (request, message) => WriteDiagnostic(devicePath, request, message));
    }

    internal Task<byte[]> SendPreparedAsync(
        string devicePath,
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false)
    {
        RazerFeatureReport.ValidatePreparedStarlightRequest(request.Span);
        return ExecuteAsync(
            devicePath,
            request.ToArray(),
            deviceWait,
            responseReportId: 0,
            cancellationToken,
            allowRemainingPacketsMismatch);
    }

    public Task<byte[]> QueryPreparedAsync(
        string devicePath,
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        RazerFeatureReport.ValidatePreparedRequest(request.Span);
        // A prepared request carries its own HID report id; the reply echoes it.
        var responseReportId = request.Span[0];
        return ExecuteAsync(
            devicePath,
            request.ToArray(),
            deviceWait,
            responseReportId,
            cancellationToken,
            allowRemainingPacketsMismatch);
    }

    public async Task SendBatchAsync(
        string devicePath,
        IReadOnlyList<byte[]> requests,
        TimeSpan rowDelay,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            throw new ArgumentException("The HID report batch cannot be empty.", nameof(requests));
        if (requests.Any(request => request.Length != RazerFeatureReport.Length))
            throw new ArgumentException("Every HID report in the batch must be 91 bytes.", nameof(requests));

        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);

        // Every report is answered. Leaving the replies queued makes the next query
        // decode the wrong report, so a batch must consume each response in order.
        foreach (var request in requests)
        {
            await QueryAsync(
                devicePath,
                request[Frame.TransactionOffset],
                request[DataSizeOffset],
                request[CommandClassOffset],
                request[CommandIdOffset],
                request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[DataSizeOffset]),
                rowDelay,
                cancellationToken,
                allowRemainingPacketsMismatch: true).ConfigureAwait(false);
        }
    }

    internal static byte NextTransactionId(ref int sequence) =>
        Routing.Next(ref sequence);

    internal static byte NextLeviathanTransactionId(ref int sequence) =>
        NextTransactionId(ref sequence);

    private async Task<byte[]> ExecuteAsync(
        string devicePath,
        byte[] request,
        TimeSpan deviceWait,
        byte responseReportId,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch,
        ushort? logicalProductId = null)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
        // ponytail: paths are bounded by locally attached HID collections; prune only if
        // long-running hot-plug churn ever makes this cache measurably large.
        var gate = HidEndpointGate.For(devicePath);
        var profile = ReplyProfile(devicePath, logicalProductId, session: false);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (profile.DrainReadMs != 0 && Retry.IsRead(request))
                await WaitForReadAsync(devicePath, profile.DrainReadMs, cancellationToken).ConfigureAwait(false);
            else
                ThrowIfNativeCallPending(devicePath);
            if (profile.OverrideReportId is { } reportId) request[0] = responseReportId = reportId;
            if (profile.DedicatedSequence)
            {
                var sequence = _dedicatedSequences.GetOrAdd(devicePath, static _ => [-1]);
                request[Frame.TransactionOffset] = Routing.Next(ref sequence[0]);
            }
            else PrepareStandardTransaction(devicePath, request, logicalProductId, freshDockHandle: true);

            try
            {
                var handle = await HidFeaturePipeline.OpenHandleAsync(devicePath, cancellationToken).ConfigureAwait(false);
                Task? pending = null;
                try
                {
                    return await Pipeline.ExchangeOnHandleAsync(
                        handle,
                        request,
                        deviceWait,
                        responseReportId,
                        cancellationToken,
                        allowRemainingPacketsMismatch,
                        profile,
                        directIo: false,
                        message => WriteDiagnostic(devicePath, request, message),
                        onPending: task => { pending = task; TrackPendingCall(devicePath, task); }).ConfigureAwait(false);
                }
                finally { DisposeHandleAfterCall(handle, pending); }
            }
            catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or NotSupportedException)
            {
                WriteDiagnostic(devicePath, request, $"failed: {exception.GetType().Name}: {exception.Message}");
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    internal static SemaphoreSlim EndpointGate(string devicePath) =>
        HidEndpointGate.For(devicePath);

    internal static bool IsForeignLightingResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> candidate) =>
        Retry.IsForeign(request, candidate);

    internal static Task<byte[]> ExecuteOnHandleAsync(
        SafeFileHandle handle, byte[] request, TimeSpan deviceWait, byte responseReportId, CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch, string devicePath, ushort? logicalProductId = null, bool session = false,
        bool directIo = false, Action<Task>? onPending = null, HidFeaturePipeline.Transfer? featureIo = null) =>
        Pipeline.ExchangeOnHandleAsync(handle, request, deviceWait, responseReportId, cancellationToken, allowRemainingPacketsMismatch,
            ReplyProfile(devicePath, logicalProductId, session), directIo, onPending: onPending, featureIo: featureIo);

    internal static int GetQueryAttempts(ReadOnlySpan<byte> request) => Retry.Attempts(request);

    private void WriteDiagnostic(string devicePath, byte[] request, string message)
    {
        _diagnosticLog?.TryWrite(
            "razer-hid",
            $"path={DescribeDevicePath(devicePath)}, txn=0x{request[Frame.TransactionOffset]:X2}, size={request[DataSizeOffset]}, " +
            $"class=0x{request[CommandClassOffset]:X2}, command=0x{request[CommandIdOffset]:X2}: {message}");
    }

    internal static string DescribeDevicePath(string devicePath)
    {
        var parts = devicePath.Split('#');
        return parts.Length > 1 ? parts[1] : "<redacted>";
    }

    internal static string DescribeResponseArguments(ReadOnlySpan<byte> response) =>
        Pipeline.DescribeResponseArguments(response);
}
