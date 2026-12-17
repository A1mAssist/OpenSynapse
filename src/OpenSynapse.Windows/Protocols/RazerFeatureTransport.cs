using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Devices;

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
                request[2],
                request[6],
                request[7],
                request[8],
                request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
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
            report[2],
            report[6],
            report[7],
            report[8],
            request.Slice(RazerFeatureReport.ArgumentsOffset, report[6]),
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
                    request[2],
                    request[6],
                    request[7],
                    request[8],
                    request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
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
    private static readonly ConcurrentDictionary<string, Task> _pendingCalls =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int[]> _leviathanTransactions =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int[]> _transactionSequences =
        new(StringComparer.OrdinalIgnoreCase);
    private const int MaxQueryAttempts = 5;
    private const int MaxReadAttempts = 10;
    // Six matrix rows plus the latch are one frame. Two frames are enough to
    // distinguish a continuous writer from a single in-flight frame.
    private const int MaxForeignLightingReads = 16;
    private const int ErrorTimeout = 1460;
    private static readonly TimeSpan NativeCallTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan ForeignLightingReadDelay = TimeSpan.Zero;
    private static readonly TimeSpan QueryRetryDelay = TimeSpan.FromMilliseconds(10);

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
                request[2],
                request[6],
                request[7],
                request[8],
                request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
                rowDelay,
                cancellationToken,
                allowRemainingPacketsMismatch: true).ConfigureAwait(false);
        }
    }

    internal static bool UsesLeviathanReportId(string devicePath) =>
        DeviceIdParser.TryParse(devicePath, out _, out var productId) &&
        RazerHidDeviceCatalog.IsLeviathanV2X(productId);

    internal static byte NextTransactionId(ref int sequence) =>
        unchecked((byte)(System.Threading.Interlocked.Increment(ref sequence) & 0x1F));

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
            ThrowIfNativeCallPending(devicePath);
            if (usesLeviathanReportId)
            {
                var sequence = _leviathanTransactions.GetOrAdd(devicePath, static _ => [-1]);
                request[0] = LeviathanV2XProtocol.ReportId;
                request[2] = NextLeviathanTransactionId(ref sequence[0]);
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
                        usesMarciAudio: logicalProductId == 0x0F66,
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
        var classicLighting = candidate[7] == 0x03 && candidate[8] is 0x0A or 0x0B;
        if (classicLighting)
        {
            if (request[7] == 0x03 && request[8] is 0x0A or 0x0B) return false;
            // Existing fixed-bank writers also leave zero-status receipts.
            if (candidate[2] == 0x3F) return true;
        }
        else
        {
            if (candidate[7] != 0x0F) return false;
            if (candidate[0] != request[0]) return false;
            if (candidate[2] is 0x1F or 0xFF or 0x3F)
            {
                // Same-exchange replies, 0xFF wildcard requests, and the legacy
                // latched 0x3F receipt keep their existing retry path.
                if (request[7] == candidate[7] && request[8] == candidate[8] &&
                    (request[2] == candidate[2] || request[2] == 0xFF || candidate[2] == 0x3F))
                {
                    return false;
                }
                if (candidate[1] is not (0x00 or 0x01 or 0x02) ||
                    !RazerFeatureReport.IsAcceptedChecksum(candidate))
                {
                    return false;
                }
                return candidate[8] switch
                {
                    0x02 => candidate[6] is >= 3 and <= 12,
                    0x03 => candidate[6] is >= 8 and <= 80,
                    0x04 => candidate[6] == 3,
                    _ => false,
                };
            }
            if (candidate[8] != 0x03 || request[7] == 0x0F && request[8] == 0x03) return false;
        }

        if (candidate[0] != request[0] || candidate[1] != 0x02 || candidate[2] > 0x1E ||
            candidate[89] != RazerFeatureReport.CalculateCrc(candidate)) return false;
        return candidate[6..] is
            [2, 0x03, 0x0A, 0x05, 0, ..] or          // custom-frame latch
            [52, 0x03, 0x0B, 0xFF, 0, 0, 15, ..] or // 16-column row 0
            [8, 0x0F, 0x03, 0, 0, 0, 0, 0, ..];     // one RGB LED
    }

    internal static void ThrowIfNativeCallPending(string devicePath)
    {
        if (_pendingCalls.TryGetValue(devicePath, out var pending) && !pending.IsCompleted)
            throw new IOException("The previous HID operation is still unwinding; reconnect after it completes.");
    }

    internal static void TrackPendingCall(string devicePath, Task task)
    {
        var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
        _pendingCalls[devicePath] = task;
        _ = task.ContinueWith(completed =>
        {
            _pendingCalls.TryRemove(new KeyValuePair<string, Task>(devicePath, completed));
            maintenance.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void DisposeHandleAfterCall(SafeFileHandle handle, Task? pending)
    {
        if (pending is null || pending.IsCompleted) handle.Dispose();
        else _ = pending.ContinueWith(_ => handle.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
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
        var maxReads = MaxReadAttempts;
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
                await WaitAsync(QueryRetryDelay, directIo, cancellationToken).ConfigureAwait(false);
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
                        firstLightingTransaction == 0x3F ? ForeignLightingReadDelay : ReadRetryDelay,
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
                    firstLightingTransaction ??= candidate[2];
                    if (firstLightingFrame is null)
                    {
                        firstLightingFrame = candidate.ToArray();
                    }
                    else if (!firstLightingFrame.AsSpan(2, 87).SequenceEqual(candidate.AsSpan(2, 87)))
                    {
                        rollingLightingStream = true;
                    }
                    rollingLightingStream |= firstLightingTransaction != candidate[2];
                    maxReads = MaxForeignLightingReads;
                    readError = $"status=0x{candidate[1]:X2}, txn=0x{candidate[2]:X2}, class=0x{candidate[7]:X2}, command=0x{candidate[8]:X2}, len={candidate[6]}";
                    if (attempt == 1 && foreignLightingResponses == 2 && candidate[2] != 0x3F &&
                        (request[8] & 0x80) != 0 && queryAttempts > 1)
                    {
                        // A latched frame may have replaced the GET reply. Reissue only a GET.
                        // The one-LED writer can update faster than the 59.9 ms receiver wait.
                        // Poll this retry at the middleware's 5 ms cadence; later attempts
                        // keep the original wait if the firmware needs more time.
                        if (candidate[7] == 0x0F && deviceWait > ReadRetryDelay) nextWait = ReadRetryDelay;
                        retryOverwrittenRead = true;
                        break;
                    }
                    if (foreignLightingResponses >= MaxForeignLightingReads &&
                        (candidate[2] == 0x3F || rollingLightingStream))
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
                maxReads = MaxReadAttempts;
                var classification = ClassifyResponse(request, candidate, responseReportId,
                    usesLeviathanReportId, allowRemainingPacketsMismatch, usesMouseDockLinker, usesMarciAudio);
                if (classification == RazerResponseMatch.BusyReceipt)
                {
                    // A busy receipt left by an earlier command must not be reported as a
                    // mismatch: it says nothing about the request we just sent.
                    busyResponses++;
                    silentResponses++;
                    lastError = $"The device is busy (0x01). want txn=0x{request[2]:X2}, class=0x{request[7]:X2}, command=0x{request[8]:X2}; received txn=0x{candidate[2]:X2}, class=0x{candidate[7]:X2}, command=0x{candidate[8]:X2}, len={candidate[6]}.";
                    diagnostic?.Invoke($"attempt {attempt}: stale busy receipt ({lastError})");
                    // Another writer (a lighting frame pump) leaves its reply in the same
                    // collection. Drain it here instead of re-sending on top of it; the
                    // reply to this request is usually the next one in the buffer.
                    continue;
                }
                if (classification == RazerResponseMatch.Mismatched)
                {
                    readError = $"status=0x{candidate[1]:X2}, txn=0x{candidate[2]:X2} (want 0x{request[2]:X2}), class=0x{candidate[7]:X2} (want 0x{request[7]:X2}), command=0x{candidate[8]:X2} (want 0x{request[8]:X2}), len={candidate[6]} (want {request[6]}), crc=0x{candidate[89]:X2}, computed=0x{RazerFeatureReport.CalculateCrc(candidate):X2}, {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(candidate)}";
                    continue;
                }

                // Synapse polls the same transaction before re-sending; a re-send restarts slow flash commits.
                if ((candidate[1] == 0x01 || (usesMarciAudio && candidate[1] == 0x04)) &&
                    readAttempt < MaxReadAttempts) continue;

                response = candidate;
                break;
            }

            if (retryOverwrittenRead) continue;
            if (response is null)
            {
                var detail = readError ?? lastError ?? "No reply matched the request.";
                diagnostic?.Invoke($"attempt {attempt}: response validation failed after {maxReads} reads ({detail})");
                // A stale reply can stay latched until resent; these effect/row setters are idempotent.
                if (((request[8] & 0x80) != 0 ||
                     request[7] == 0x03 && request[8] is 0x0A or 0x0B ||
                     request[7] == 0x0F && request[8] == 0x02) &&
                    attempt < queryAttempts)
                {
                    await WaitAsync(QueryRetryDelay, directIo, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (readError is null && busyResponses > 0)
                    throw new RazerDeviceTimeoutException(detail, retryableBusy: true, requiresSessionReopen: true);
                throw new RazerReportMismatchException(
                    $"No matching response after {maxReads} reads: {detail}");
            }

            if (response[1] == 0x02)
            {
                // The firmware answers a successful command without echoing the payload, so
                // the response arguments are the only evidence of what it actually stored.
                if (LocalDiagnosticLog.TraceSuccessfulHidRequests)
                {
                    diagnostic?.Invoke($"attempt {attempt}: success, status=0x02, {DescribeResponseArguments(response)}");
                }
                return response;
            }
            else if (response[1] == 0x01)
            {
                // Busy is a resend request for reads and writes alike; it never confirms
                // that a write reached the device.
                lastError = "The device is busy (0x01).";
                silentResponses++;
                busyResponses++;
                diagnostic?.Invoke($"attempt {attempt}: {lastError}; retrying");
            }
            else if (response[1] == 0x05)
            {
                throw new NotSupportedException(
                    $"The device does not support this command. {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}");
            }
            else if (response[1] == 0x03)
            {
                rejectedResponses++;
                lastError = $"The device rejected the query (0x03), {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}.";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }
            else
            {
                if (response[1] == 0x04)
                {
                    silentResponses++;
                }

                lastError = response[1] switch
                {
                    0x01 => "The device is busy (0x01).",
                    0x04 => $"The device did not answer this command (0x04).",
                    _ => $"Device response status: 0x{response[1]:X2}.",
                };
                lastError += $" {RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response)}";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }

            await WaitAsync(QueryRetryDelay, directIo, cancellationToken).ConfigureAwait(false);
        }

        if (rejectedResponses == queryAttempts)
            throw new RazerCommandRejectedException(lastError!);

        // A dead endpoint fails every command on its path, so busy/silent means the
        // firmware does not answer this command, not that the transport is gone.
        if (busyResponses > 0)
            throw new RazerDeviceTimeoutException(lastError ?? "The device is busy (0x01).",
                retryableBusy: true);

        if (silentResponses == queryAttempts)
            throw new RazerDeviceTimeoutException(lastError ?? "The device did not answer this command.",
                busyResponses > 0);

        throw new InvalidOperationException(lastError ?? "Razer feature query failed.");
    }

    // Start/Stop may already have run when their acknowledgement is lost.
    internal static int GetQueryAttempts(ReadOnlySpan<byte> request) =>
        request.Length == RazerFeatureReport.Length && request[7] == 0x0B && request[8] == 0x09
            ? 1 : MaxQueryAttempts;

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
                using var timer = NativeMethods.CreateWaitableTimerEx(
                    IntPtr.Zero, null, NativeMethods.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                    NativeMethods.TIMER_MODIFY_STATE | NativeMethods.SYNCHRONIZE);
                if (timer.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                var dueTime = -delay.Ticks;
                if (!NativeMethods.SetWaitableTimer(timer, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, false) ||
                    NativeMethods.WaitForSingleObject(timer, uint.MaxValue) != 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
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
            $"path={DescribeDevicePath(devicePath)}, txn=0x{request[2]:X2}, size={request[6]}, class=0x{request[7]:X2}, command=0x{request[8]:X2}: {message}");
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
        return $"len={response[6]}, args={Convert.ToHexString(response[RazerFeatureReport.ArgumentsOffset..(RazerFeatureReport.ArgumentsOffset + length)])}";
    }

    private static class NativeMethods
    {
        internal const uint GENERIC_WRITE = 0x40000000;
        internal const uint FILE_SHARE_READ = 0x00000001;
        internal const uint FILE_SHARE_WRITE = 0x00000002;
        internal const uint OPEN_EXISTING = 3;
        internal const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        internal const uint TIMER_MODIFY_STATE = 0x00000002;
        internal const uint SYNCHRONIZE = 0x00100000;

        [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeWaitHandle CreateWaitableTimerEx(
            IntPtr timerAttributes, string? timerName, uint flags, uint desiredAccess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
            IntPtr completionRoutine, IntPtr completionArgument, [MarshalAs(UnmanagedType.Bool)] bool resume);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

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
