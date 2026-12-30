using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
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
    // Feature reports are a request/response pair on one HID collection. Discovery,
    // telemetry and device pages each own a transport instance, so the gate must be
    // process-wide; otherwise one transport can read another's response.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _gates =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int[]> _leviathanTransactions =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int[]> _transactionSequences =
        new(StringComparer.OrdinalIgnoreCase);
    private const int ErrorTimeout = 1460;
    private static readonly TimeSpan NativeCallTimeout = TimeSpan.FromSeconds(2);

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
        var handle = await OpenHandleAsync(devicePath, cancellationToken).ConfigureAwait(false);
        var gate = _gates.GetOrAdd(devicePath, static _ => new SemaphoreSlim(1, 1));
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

    internal static bool UsesLeviathanReportId(string devicePath) =>
        DeviceIdParser.TryParse(devicePath, out _, out var productId) &&
        RazerHidDeviceCatalog.IsLeviathanV2X(productId);

    internal static byte NextTransactionId(ref int sequence) =>
        unchecked((byte)(Interlocked.Increment(ref sequence) & RazerAccessoryProtocol.TransactionMask));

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
        var gate = _gates.GetOrAdd(devicePath, static _ => new SemaphoreSlim(1, 1));
        var usesLeviathanReportId = UsesLeviathanReportId(devicePath);
        var usesMouseDockLinker = UsesMouseDockLinker(devicePath);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (usesLeviathanReportId && Reply.IsGet(request))
                await WaitForLeviathanReadAsync(devicePath, cancellationToken).ConfigureAwait(false);
            else
                ThrowIfNativeCallPending(devicePath);
            if (usesLeviathanReportId)
            {
                var sequence = _leviathanTransactions.GetOrAdd(devicePath, static _ => [-1]);
                request[0] = LeviathanV2XProtocol.ReportId;
                request[Frame.TransactionOffset] = NextLeviathanTransactionId(ref sequence[0]);
                responseReportId = LeviathanV2XProtocol.ReportId;
            }
            else PrepareStandardTransaction(devicePath, request, logicalProductId, freshDockHandle: true);

            try
            {
                var handle = await OpenHandleAsync(devicePath, cancellationToken).ConfigureAwait(false);
                Task? pending = null;
                try
                {
                    return await ExecuteOnHandleAsync(
                        handle,
                        request,
                        deviceWait,
                        responseReportId,
                        cancellationToken,
                        allowRemainingPacketsMismatch,
                        usesLeviathanReportId,
                        usesMouseDockLinker,
                        directIo: false,
                        message => WriteDiagnostic(devicePath, request, message),
                        usesMarciAudio: RazerAudioFeatureProtocol.IsMarci(logicalProductId),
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
        _gates.GetOrAdd(devicePath, static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Identify lighting frames written through another transaction bank, including the
    /// fixed middle/FF banks used by mice and docks, so they are never accepted as the
    /// reply to an unrelated query.
    /// </summary>
    internal static bool IsForeignLightingResponse(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> candidate)
    {
        if (request.Length != RazerFeatureReport.Length ||
            candidate.Length != RazerFeatureReport.Length)
        {
            return false;
        }
        var transaction = candidate[Frame.TransactionOffset];
        if (Lighting.Classic(candidate))
        {
            if (Lighting.Classic(request)) return false;
            // Existing fixed-bank writers also leave zero-status receipts.
            if (transaction == Lighting.Latched) return true;
        }
        else
        {
            if (candidate[CommandClassOffset] != Lighting.ExtendedClass) return false;
            if (candidate[0] != request[0]) return false;
            if (Lighting.FixedBanks.AsSpan().Contains(transaction))
            {
                // Same-exchange replies, 0xFF wildcard requests, and the legacy
                // latched 0x3F receipt keep their existing retry path.
                if (Frame.MatchesEcho(request, candidate, ignoreRemaining: true) &&
                    (request[Frame.TransactionOffset] == transaction ||
                     request[Frame.TransactionOffset] == Frame.WildcardTransaction || transaction == Lighting.Latched))
                {
                    return false;
                }
                if (!Lighting.Statuses.AsSpan().Contains(candidate[Frame.StatusOffset]) ||
                    !RazerFeatureReport.IsAcceptedChecksum(candidate))
                {
                    return false;
                }
                return Lighting.FixedSize(candidate);
            }
            if (!Lighting.Row(candidate) || Lighting.Row(request)) return false;
        }

        return candidate[0] == request[0] && candidate[Frame.StatusOffset] == Reply.Success && transaction < Routing.Count &&
            Frame.ValidChecksum(candidate) && Lighting.RollingPrefix(candidate);
    }

    private static async Task<SafeFileHandle> OpenHandleAsync(
        string devicePath,
        CancellationToken cancellationToken)
    {
        var openResult = await Task.Run(() =>
        {
            var handle = NativeMethods.CreateFile(
                devicePath,
                NativeMethods.GENERIC_WRITE,
                NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                IntPtr.Zero,
                NativeMethods.OPEN_EXISTING,
                0,
                IntPtr.Zero);
            return (Handle: handle, Error: Marshal.GetLastWin32Error());
        }, cancellationToken).ConfigureAwait(false);
        if (!openResult.Handle.IsInvalid)
        {
            return openResult.Handle;
        }

        openResult.Handle.Dispose();
        throw new Win32Exception(openResult.Error, "Could not open the Razer feature collection.");
    }

    internal delegate (bool Success, int Error) FeatureIo(SafeFileHandle handle, byte[] report, bool write);

    internal static async Task<byte[]> ExecuteOnHandleAsync(
        SafeFileHandle handle,
        byte[] request,
        TimeSpan deviceWait,
        byte responseReportId,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch,
        bool usesLeviathanReportId,
        bool usesMouseDockLinker,
        bool directIo = false,
        Action<string>? diagnostic = null,
        bool usesMarciAudio = false,
        Action<Task>? onPending = null,
        FeatureIo? featureIo = null)
    {
        string? lastError = null;
        var rejectedResponses = 0;
        var silentResponses = 0;
        var busyResponses = 0;
        var foreignLightingResponses = 0;
        byte? firstLightingTransaction = null;
        byte[]? firstLightingFrame = null;
        var rollingLightingStream = false;
        var nextWait = deviceWait;
        var maxReads = Reply.Reads;
        var queryAttempts = GetQueryAttempts(request);
        for (var attempt = 1; attempt <= queryAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var setResult = await SetFeatureAsync(handle, request, directIo, cancellationToken, onPending, featureIo)
                .ConfigureAwait(false);
            if (!setResult.Success)
            {
                if (setResult.Error == ErrorTimeout)
                    throw new RazerDeviceTimeoutException(
                        "The HID feature write did not complete; the endpoint is not answering.");
                lastError = new Win32Exception(setResult.Error).Message;
                diagnostic?.Invoke($"attempt {attempt}: HidD_SetFeature failed, win32={setResult.Error} ({lastError})");
                await WaitAsync(Reply.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await WaitAsync(nextWait, directIo, cancellationToken).ConfigureAwait(false);
            nextWait = deviceWait;
            byte[]? response = null;
            string? readError = null;
            var retryOverwrittenRead = false;
            for (var readAttempt = 1; readAttempt <= maxReads; readAttempt++)
            {
                if (readAttempt > 1)
                {
                    await WaitAsync(
                        firstLightingTransaction == Lighting.Latched ? TimeSpan.Zero : Reply.ReadDelay,
                        directIo,
                        cancellationToken).ConfigureAwait(false);
                }

                var candidate = new byte[RazerFeatureReport.Length];
                candidate[0] = responseReportId;
                var getResult = await GetFeatureAsync(handle, candidate, directIo, cancellationToken, onPending, featureIo)
                    .ConfigureAwait(false);
                if (!getResult.Success)
                {
                    if (getResult.Error == ErrorTimeout)
                        throw new RazerDeviceTimeoutException(
                            "The HID feature read did not complete; the endpoint is not answering.");
                    throw new Win32Exception(getResult.Error, "Razer feature response could not be read.");
                }

                if (IsForeignLightingResponse(request, candidate))
                {
                    // A rolling transaction must actually advance. Repeated reads of a
                    // single latched receipt are not proof of a continuous writer.
                    foreignLightingResponses++;
                    firstLightingTransaction ??= candidate[Frame.TransactionOffset];
                    if (firstLightingFrame is null)
                    {
                        firstLightingFrame = candidate.ToArray();
                    }
                    else if (!firstLightingFrame.AsSpan()[Frame.TransactionOffset..Frame.ChecksumOffset]
                        .SequenceEqual(candidate.AsSpan()[Frame.TransactionOffset..Frame.ChecksumOffset]))
                    {
                        rollingLightingStream = true;
                    }
                    rollingLightingStream |= firstLightingTransaction != candidate[Frame.TransactionOffset];
                    maxReads = Reply.ForeignReads;
                    readError = $"status=0x{candidate[Frame.StatusOffset]:X2}, txn=0x{candidate[Frame.TransactionOffset]:X2}, " +
                        $"class=0x{candidate[CommandClassOffset]:X2}, command=0x{candidate[CommandIdOffset]:X2}, len={candidate[DataSizeOffset]}";
                    if (attempt == 1 && foreignLightingResponses == 2 && candidate[Frame.TransactionOffset] != Lighting.Latched &&
                        Reply.IsGet(request) && queryAttempts > 1)
                    {
                        // A latched frame may have replaced the GET reply. Reissue only a GET.
                        // The one-LED writer can update faster than the 59.9 ms receiver wait.
                        // Poll this retry at the middleware's 5 ms cadence; later attempts
                        // keep the original wait if the firmware needs more time.
                        if (candidate[CommandClassOffset] == Lighting.ExtendedClass && deviceWait > Reply.ReadDelay) nextWait = Reply.ReadDelay;
                        retryOverwrittenRead = true;
                        break;
                    }
                    if (foreignLightingResponses >= Reply.ForeignReads &&
                        (candidate[Frame.TransactionOffset] == Lighting.Latched || rollingLightingStream))
                    {
                        diagnostic?.Invoke(
                            $"attempt {attempt}: foreign lighting writer held the feature report for {foreignLightingResponses} reads ({readError})");
                        throw new RazerEndpointContentionException(
                            $"{RazerEndpointContentionException.LightingConflict} Stop competing lighting or Chroma output, then retry. " +
                            $"Last foreign reply: {readError}.");
                    }
                    continue;
                }

                // Count consecutive lighting receipts only, including across a GET retry.
                foreignLightingResponses = 0;
                firstLightingTransaction = null;
                firstLightingFrame = null;
                rollingLightingStream = false;
                maxReads = Reply.Reads;
                var classification = ClassifyResponse(request, candidate, responseReportId,
                    usesLeviathanReportId, allowRemainingPacketsMismatch, usesMouseDockLinker, usesMarciAudio);
                if (classification == RazerResponseMatch.BusyReceipt)
                {
                    // A busy receipt left by an earlier command must not be reported as a
                    // mismatch: it says nothing about the request we just sent.
                    busyResponses++;
                    silentResponses++;
                    lastError = $"The device is busy (0x{Reply.Busy:X2}). want txn=0x{request[Frame.TransactionOffset]:X2}, " +
                        $"class=0x{request[CommandClassOffset]:X2}, command=0x{request[CommandIdOffset]:X2}; " +
                        $"received txn=0x{candidate[Frame.TransactionOffset]:X2}, class=0x{candidate[CommandClassOffset]:X2}, " +
                        $"command=0x{candidate[CommandIdOffset]:X2}, len={candidate[DataSizeOffset]}.";
                    diagnostic?.Invoke($"attempt {attempt}: stale busy receipt ({lastError})");
                    // Another writer (a lighting frame pump) leaves its reply in the same
                    // collection. Drain it here instead of re-sending on top of it; the
                    // reply to this request is usually the next one in the buffer.
                    continue;
                }
                if (classification == RazerResponseMatch.Mismatched)
                {
                    readError = $"status=0x{candidate[Frame.StatusOffset]:X2}, " +
                        $"txn=0x{candidate[Frame.TransactionOffset]:X2} (want 0x{request[Frame.TransactionOffset]:X2}), " +
                        $"class=0x{candidate[CommandClassOffset]:X2} (want 0x{request[CommandClassOffset]:X2}), " +
                        $"command=0x{candidate[CommandIdOffset]:X2} (want 0x{request[CommandIdOffset]:X2}), " +
                        $"len={candidate[DataSizeOffset]} (want {request[DataSizeOffset]}), crc=0x{candidate[Frame.ChecksumOffset]:X2}, " +
                        $"computed=0x{RazerFeatureReport.CalculateCrc(candidate):X2}, {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(candidate)}";
                    continue;
                }

                // Synapse polls the same transaction before re-sending; a re-send restarts slow flash commits.
                if ((candidate[Frame.StatusOffset] == Reply.Busy || (usesMarciAudio && candidate[Frame.StatusOffset] == Reply.Silent)) &&
                    readAttempt < Reply.Reads) continue;

                response = candidate;
                break;
            }

            if (retryOverwrittenRead) continue;
            if (response is null)
            {
                var detail = readError ?? lastError ?? "No reply matched the request.";
                diagnostic?.Invoke($"attempt {attempt}: response validation failed after {maxReads} reads ({detail})");
                // A stale reply can stay latched until resent; these effect/row setters are idempotent.
                if ((Reply.IsGet(request) || Lighting.Retryable(request)) &&
                    attempt < queryAttempts)
                {
                    await WaitAsync(Reply.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (readError is null && busyResponses > 0)
                    throw new RazerDeviceTimeoutException(detail, retryableBusy: true, requiresSessionReopen: true);
                throw new RazerReportMismatchException(
                    $"No matching response after {maxReads} reads: {detail}");
            }

            if (response[Frame.StatusOffset] == Reply.Success)
            {
                // The firmware answers a successful command without echoing the payload, so
                // the response arguments are the only evidence of what it actually stored.
                if (LocalDiagnosticLog.TraceSuccessfulHidRequests)
                {
                    diagnostic?.Invoke($"attempt {attempt}: success, status=0x{Reply.Success:X2}, {DescribeResponseArguments(response)}");
                }
                return response;
            }
            else if (response[Frame.StatusOffset] == Reply.Busy)
            {
                // Busy is a resend request for reads and writes alike; it never confirms
                // that a write reached the device.
                lastError = $"The device is busy (0x{Reply.Busy:X2}).";
                silentResponses++;
                busyResponses++;
                diagnostic?.Invoke($"attempt {attempt}: {lastError}; retrying");
            }
            else if (response[Frame.StatusOffset] == Reply.Unsupported)
            {
                throw new RazerCommandUnsupportedException(
                    $"The device does not support this command. {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}");
            }
            else if (response[Frame.StatusOffset] == Reply.Rejected)
            {
                rejectedResponses++;
                lastError = $"The device rejected the query (0x{Reply.Rejected:X2}), {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}.";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }
            else
            {
                if (response[Frame.StatusOffset] == Reply.Silent) silentResponses++;
                lastError = response[Frame.StatusOffset] == Reply.Silent
                    ? $"The device did not answer this command (0x{Reply.Silent:X2})."
                    : $"Device response status: 0x{response[Frame.StatusOffset]:X2}.";
                lastError += $" {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }

            await WaitAsync(Reply.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
        }

        if (rejectedResponses == queryAttempts)
            throw new RazerCommandRejectedException(lastError!);

        // A dead endpoint fails every command on its path, so busy/silent means the
        // firmware does not answer this command, not that the transport is gone.
        if (busyResponses > 0)
            throw new RazerDeviceTimeoutException(lastError ?? $"The device is busy (0x{Reply.Busy:X2}).",
                retryableBusy: true);

        if (silentResponses == queryAttempts)
            throw new RazerDeviceTimeoutException(lastError ?? "The device did not answer this command.",
                busyResponses > 0);

        throw new InvalidOperationException(lastError ?? "Razer feature query failed.");
    }

    // Start/Stop may already have run when their acknowledgement is lost.
    internal static int GetQueryAttempts(ReadOnlySpan<byte> request) =>
        request.Length == RazerFeatureReport.Length && IsCommand(request, RazerAccessoryWire.Sensor.SetControl)
            ? 1 : Reply.Queries;

    private static async Task<(bool Success, int Error)> SetFeatureAsync(
        SafeFileHandle handle,
        byte[] request,
        bool directIo,
        CancellationToken cancellationToken,
        Action<Task>? onPending = null,
        FeatureIo? featureIo = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (directIo)
        {
            if (featureIo is not null) return featureIo(handle, request, true);
            var success = NativeMethods.HidD_SetFeature(handle, request, request.Length);
            return (success, Marshal.GetLastWin32Error());
        }

        try
        {
            return await CancellableNativeCall.RunAsync(() =>
            {
                if (featureIo is not null) return featureIo(handle, request, true);
                var success = NativeMethods.HidD_SetFeature(handle, request, request.Length);
                return (Success: success, Error: Marshal.GetLastWin32Error());
            }, NativeCallTimeout, cancellationToken, onPending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A wedged endpoint keeps the request queued in the HID driver and every
            // later call queues behind it, so the attempt has to fail instead of wait.
            return (false, ErrorTimeout);
        }
    }

    private static async Task<(bool Success, int Error)> GetFeatureAsync(
        SafeFileHandle handle,
        byte[] request,
        bool directIo,
        CancellationToken cancellationToken,
        Action<Task>? onPending = null,
        FeatureIo? featureIo = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (directIo)
        {
            if (featureIo is not null) return featureIo(handle, request, false);
            var success = NativeMethods.HidD_GetFeature(handle, request, request.Length);
            return (success, Marshal.GetLastWin32Error());
        }

        try
        {
            return await CancellableNativeCall.RunAsync(() =>
            {
                if (featureIo is not null) return featureIo(handle, request, false);
                var success = NativeMethods.HidD_GetFeature(handle, request, request.Length);
                return (Success: success, Error: Marshal.GetLastWin32Error());
            }, NativeCallTimeout, cancellationToken, onPending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (false, ErrorTimeout);
        }
    }

    private static async Task WaitAsync(
        TimeSpan delay,
        bool directIo,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        if (directIo)
        {
            if (delay <= TimeSpan.FromMilliseconds(1))
            {
                // Sleep(1) can stretch each keyboard row to a 15.6 ms scheduler tick.
                HighResolutionTimer.Sleep(delay);
            }
            else
            {
                Thread.Sleep(delay);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }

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

    /// <summary>
    /// Formats the response payload for the diagnostic log. Some devices declare a
    /// one-byte payload but answer in the second byte, so a fixed window is shown
    /// instead of the declared length.
    /// </summary>
    internal static string DescribeResponseArguments(ReadOnlySpan<byte> response)
    {
        var length = Math.Min(8, response.Length - RazerFeatureReport.ArgumentsOffset);
        return $"len={response[DataSizeOffset]}, args={Convert.ToHexString(response[RazerFeatureReport.ArgumentsOffset..(RazerFeatureReport.ArgumentsOffset + length)])}";
    }

    private static class NativeMethods
    {
        internal const uint GENERIC_WRITE = 0x40000000;
        internal const uint FILE_SHARE_READ = 0x00000001;
        internal const uint FILE_SHARE_WRITE = 0x00000002;
        internal const uint OPEN_EXISTING = 3;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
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
        internal static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);
    }
}
