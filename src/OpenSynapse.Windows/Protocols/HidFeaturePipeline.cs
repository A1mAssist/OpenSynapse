using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.Windows.Protocols;

// One compiled frame and policy per binding. The host supplies catalog facts, maintenance and errors.
internal sealed partial class HidFeaturePipeline
{
    internal enum Failure { PendingRead, Timeout, Busy, StaleBusy, Rejected, Unsupported, Mismatch, Contended }
    internal delegate (bool Success, int Error) Transfer(SafeFileHandle handle, byte[] report, bool write);
    private const int ErrorTimeout = 1460;
    private static readonly TimeSpan NativeCallTimeout = TimeSpan.FromSeconds(2);
    private readonly HidTransactionRules _routing;
    private readonly Func<string, ushort?, HidTransactionRules.Input> _lookup;
    private readonly Func<string, IDisposable> _enterOperation;
    private readonly Func<Failure, string, Exception> _failure;
    private HidFeatureFrame Frame { get; }
    private HidFeatureReplyRules Replies { get; }
    private HidFeatureRetryRules Retry { get; }

    internal HidFeaturePipeline(HidFeatureFrame frame, HidTransactionRules routing, HidFeatureReplyRules replies,
        HidFeatureRetryRules retry, Func<string, ushort?, HidTransactionRules.Input> lookup,
        Func<string, IDisposable> enterOperation, Func<Failure, string, Exception> failure)
    {
        Frame = frame;
        Replies = replies;
        Retry = retry;
        _routing = routing;
        _lookup = lookup;
        _enterOperation = enterOperation;
        _failure = failure;
    }

    private static Task<SafeFileHandle> OpenHandleAsync(string devicePath, CancellationToken token) =>
        Task.Run(() => HidFeatureIo.OpenWrite(devicePath, "Could not open the HID feature collection."), token);

    internal async Task<byte[]> ExchangeOnHandleAsync(
        SafeFileHandle handle,
        byte[] request,
        TimeSpan deviceWait,
        byte responseReportId,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch,
        HidFeatureReplyRules.Profile profile,
        bool directIo = false,
        Action<string>? diagnostic = null,
        Action<Task>? onPending = null,
        Transfer? featureIo = null,
        Action? invalidate = null)
    {
        string? lastError = null;
        var rejectedResponses = 0;
        var silentResponses = 0;
        var busyResponses = 0;
        var retry = new HidFeatureRetryRules.State(Retry, request, deviceWait);
        var engine = new HidReportEngine(retry.Attempts, retry.ReadLimit);
        string? readError = null;

        async ValueTask<bool> Send()
        {
            var attempt = engine.Attempt;
            var setResult = await TransferFeatureAsync(handle, request, write: true, directIo, cancellationToken, onPending, featureIo)
                .ConfigureAwait(false);
            if (!setResult.Success)
            {
                if (setResult.Error == ErrorTimeout)
                    throw _failure(Failure.Timeout,
                        "The HID feature write did not complete; the endpoint is not answering.");
                lastError = new Win32Exception(setResult.Error).Message;
                diagnostic?.Invoke($"attempt {attempt}: HidD_SetFeature failed, win32={setResult.Error} ({lastError})");
                await WaitAsync(Retry.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
                return false;
            }

            await WaitAsync(retry.AfterSend(), directIo, cancellationToken).ConfigureAwait(false);
            readError = null;
            return true;
        }

        async ValueTask<HidReply> Receive()
        {
            var attempt = engine.Attempt;
            var readAttempt = engine.Read;
            if (readAttempt > 1) await WaitAsync(retry.ReadDelay, directIo, cancellationToken).ConfigureAwait(false);

            var candidate = new byte[Frame.Length];
            candidate[0] = responseReportId;
            var getResult = await TransferFeatureAsync(handle, candidate, write: false, directIo, cancellationToken, onPending, featureIo)
                .ConfigureAwait(false);
            if (!getResult.Success)
            {
                if (getResult.Error == ErrorTimeout)
                    throw _failure(Failure.Timeout,
                        "The HID feature read did not complete; the endpoint is not answering.");
                throw new Win32Exception(getResult.Error, "HID feature response could not be read.");
            }

            var conflict = retry.Observe(candidate, attempt);
            engine.ReadLimit = retry.ReadLimit;
            if (conflict != HidFeatureRetryRules.Conflict.None)
            {
                readError = $"status=0x{candidate[Frame.StatusOffset]:X2}, txn=0x{candidate[Frame.TransactionOffset]:X2}, " +
                    $"class=0x{candidate[Frame.ClassOffset]:X2}, command=0x{candidate[Frame.IdOffset]:X2}, len={candidate[Frame.SizeOffset]}";
                if (conflict == HidFeatureRetryRules.Conflict.Contended)
                {
                    diagnostic?.Invoke(
                        $"attempt {attempt}: another writer held the feature report for {retry.Consecutive} reads ({readError})");
                    throw _failure(Failure.Contended, readError);
                }
                return conflict == HidFeatureRetryRules.Conflict.ResendRead ? HidReply.SendAgain : HidReply.ReadAgain;
            }

            var classification = Replies.Classify(profile, request, candidate, responseReportId,
                allowRemainingPacketsMismatch, canPoll: readAttempt < engine.ReadLimit);
            if (classification == HidFeatureReplyRules.Result.StaleBusy)
            {
                // A busy receipt left by an earlier command must not be reported as a
                // mismatch: it says nothing about the request we just sent.
                busyResponses++;
                silentResponses++;
                lastError = $"The device is busy (0x{Replies.Busy:X2}). want txn=0x{request[Frame.TransactionOffset]:X2}, " +
                    $"class=0x{request[Frame.ClassOffset]:X2}, command=0x{request[Frame.IdOffset]:X2}; " +
                    $"received txn=0x{candidate[Frame.TransactionOffset]:X2}, class=0x{candidate[Frame.ClassOffset]:X2}, " +
                    $"command=0x{candidate[Frame.IdOffset]:X2}, len={candidate[Frame.SizeOffset]}.";
                diagnostic?.Invoke($"attempt {attempt}: stale busy receipt ({lastError})");
                // Another writer may leave its reply in the same
                // collection. Drain it here instead of re-sending on top of it; the
                // reply to this request is usually the next one in the buffer.
                return HidReply.ReadAgain;
            }
            if (classification == HidFeatureReplyRules.Result.Mismatched)
            {
                readError = $"status=0x{candidate[Frame.StatusOffset]:X2}, " +
                    $"txn=0x{candidate[Frame.TransactionOffset]:X2} (want 0x{request[Frame.TransactionOffset]:X2}), " +
                    $"class=0x{candidate[Frame.ClassOffset]:X2} (want 0x{request[Frame.ClassOffset]:X2}), " +
                    $"command=0x{candidate[Frame.IdOffset]:X2} (want 0x{request[Frame.IdOffset]:X2}), " +
                    $"len={candidate[Frame.SizeOffset]} (want {request[Frame.SizeOffset]}), crc=0x{candidate[Frame.ChecksumOffset]:X2}, " +
                    $"computed=0x{Frame.Checksum(candidate):X2}, {DescribeResponsePrefix(candidate)}";
                // Firmware can publish the header before the checksum; poll at its device cadence, without resending.
                if (readAttempt < engine.ReadLimit && candidate[0] == responseReportId &&
                    candidate[Frame.SizeOffset] == request[Frame.SizeOffset] &&
                    Frame.MatchesTransaction(request, candidate, allowRemainingPacketsMismatch) && !Frame.ValidChecksum(candidate))
                    await WaitAsync(deviceWait, directIo, cancellationToken).ConfigureAwait(false);
                return HidReply.ReadAgain;
            }

            // Poll the same transaction first: a resend restarts slow flash commits.
            if (classification == HidFeatureReplyRules.Result.Poll) return HidReply.ReadAgain;

            if (classification == HidFeatureReplyRules.Result.Success)
            {
                // The firmware answers a successful command without echoing the payload, so
                // the response arguments are the only evidence of what it actually stored.
                if (LocalDiagnosticLog.TraceSuccessfulHidRequests)
                {
                    diagnostic?.Invoke($"attempt {attempt}: success, status=0x{Replies.Success:X2}, {DescribeResponseArguments(candidate)}");
                }
                return new(candidate);
            }
            else if (classification == HidFeatureReplyRules.Result.Busy)
            {
                // Busy is a resend request for reads and writes alike; it never confirms
                // that a write reached the device.
                lastError = $"The device is busy (0x{Replies.Busy:X2}).";
                silentResponses++;
                busyResponses++;
                diagnostic?.Invoke($"attempt {attempt}: {lastError}; retrying");
            }
            else if (classification == HidFeatureReplyRules.Result.Unsupported)
            {
                throw _failure(Failure.Unsupported,
                    $"The device does not support this command. {DescribeResponsePrefix(candidate)}");
            }
            else if (classification == HidFeatureReplyRules.Result.Rejected)
            {
                rejectedResponses++;
                lastError = $"The device rejected the query (0x{Replies.Rejected:X2}), {DescribeResponsePrefix(candidate)}.";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }
            else
            {
                if (classification == HidFeatureReplyRules.Result.Silent) silentResponses++;
                lastError = classification == HidFeatureReplyRules.Result.Silent
                    ? $"The device did not answer this command (0x{Replies.Silent:X2})."
                    : $"Device response status: 0x{candidate[Frame.StatusOffset]:X2}.";
                lastError += $" {DescribeResponsePrefix(candidate)}";
                diagnostic?.Invoke($"attempt {attempt}: {lastError}");
            }

            await WaitAsync(Retry.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
            return HidReply.SendAgain;
        }

        async ValueTask NoMatch()
        {
            var attempt = engine.Attempt;
            var detail = readError ?? lastError ?? "No reply matched the request.";
            diagnostic?.Invoke($"attempt {attempt}: response validation failed after {engine.ReadLimit} reads ({detail})");
            if (retry.MayResendMismatch(attempt))
            {
                await WaitAsync(Retry.QueryDelay, directIo, cancellationToken).ConfigureAwait(false);
                return;
            }
            invalidate?.Invoke();
            if (readError is null && busyResponses > 0) throw _failure(Failure.StaleBusy, detail);
            throw _failure(Failure.Mismatch,
                $"No matching response after {engine.ReadLimit} reads: {detail}");
        }

        var result = await engine.ExchangeAsync(Send, Receive, cancellationToken, NoMatch).ConfigureAwait(false);
        if (result is not null) return result;
        if (rejectedResponses == retry.Attempts)
            throw _failure(Failure.Rejected, lastError!);

        // A dead endpoint fails every command on its path, so busy/silent means the
        // firmware does not answer this command, not that the transport is gone.
        if (busyResponses > 0)
            throw _failure(Failure.Busy, lastError ?? $"The device is busy (0x{Replies.Busy:X2}).");

        if (silentResponses == retry.Attempts)
            throw _failure(Failure.Timeout, lastError ?? "The device did not answer this command.");

        throw new InvalidOperationException(lastError ?? "HID feature query failed.");
    }

    private static async Task<(bool Success, int Error)> TransferFeatureAsync(
        SafeFileHandle handle,
        byte[] report,
        bool write,
        bool directIo,
        CancellationToken cancellationToken,
        Action<Task>? onPending = null,
        Transfer? featureIo = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transfer = featureIo ?? HidFeatureIo.Transfer;
        if (directIo) return transfer(handle, report, write);

        try
        {
            return await CancellableNativeCall.RunAsync(() => transfer(handle, report, write),
                NativeCallTimeout, cancellationToken, onPending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A wedged endpoint keeps every later call queued behind it. Do not retry.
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
                // Sleep(1) can stretch each row to a 15.6 ms scheduler tick.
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

    internal string DescribeResponsePrefix(ReadOnlySpan<byte> response) =>
        $"status=0x{Read(response, Frame.StatusOffset):X2}, dataSize={Read(response, Frame.SizeOffset)}, prefix={Prefix(response)}";

    internal string DescribeCapabilityProbeFailure(ushort productId, string capability,
        byte[] request, byte[]? response, Exception? error)
    {
        var classId = Read(request, Frame.ClassOffset);
        var commandId = Read(request, Frame.IdOffset);
        var detail = response is null ? "status=-- size=-- data=--"
            : $"status={Read(response, Frame.StatusOffset):X2} size={Read(response, Frame.SizeOffset)} data={Prefix(response)}";
        var suffix = error is null ? string.Empty : $" error={error.GetType().Name}: {error.Message}";
        return $"capability-probe {capability} pid={productId:X4} class={classId:X2} id={commandId:X2} {detail}{suffix}";
    }

    private static int Read(ReadOnlySpan<byte> data, int offset) => offset < data.Length ? data[offset] : 0;
    private static string Prefix(ReadOnlySpan<byte> data) => Convert.ToHexString(data[..Math.Min(16, data.Length)]);

    /// <summary>
    /// Formats the response payload for the diagnostic log. Some devices declare a
    /// one-byte payload but answer in the second byte, so a fixed window is shown
    /// instead of the declared length.
    /// </summary>
    internal string DescribeResponseArguments(ReadOnlySpan<byte> response)
    {
        var length = Math.Min(8, response.Length - Frame.PayloadOffset);
        return $"len={response[Frame.SizeOffset]}, args={Convert.ToHexString(response[Frame.PayloadOffset..(Frame.PayloadOffset + length)])}";
    }
}
