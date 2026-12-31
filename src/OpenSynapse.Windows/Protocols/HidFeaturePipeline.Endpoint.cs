using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal sealed partial class HidFeaturePipeline
{
    private readonly ConcurrentDictionary<string, int[]> _dedicatedSequences = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int[]> _transactionSequences = new(StringComparer.OrdinalIgnoreCase);

    internal Endpoint Bind(string path, ushort? logical, bool persistent = false, bool paced = false,
        Action<byte[], string>? diagnostic = null, Func<CancellationToken, Task<SafeFileHandle>>? openHandle = null,
        Transfer? transfer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(this, path, logical, _lookup(path, logical), persistent, paced, diagnostic, openHandle, transfer);
    }

    internal byte[] Snapshot(ReadOnlyMemory<byte> request)
    {
        if (request.Length != Frame.Length)
            throw new ArgumentException($"An HID report must contain {Frame.Length} bytes.", nameof(request));
        return request.ToArray();
    }

    // The same exchange owns both short-lived and persistent handles. A binding freezes
    // the catalog facts, but the transaction decision still depends on each command.
    internal sealed class Endpoint(HidFeaturePipeline owner, string path, ushort? logical,
        HidTransactionRules.Input facts, bool persistent, bool paced, Action<byte[], string>? diagnostic,
        Func<CancellationToken, Task<SafeFileHandle>>? openHandle, Transfer? transfer) : IAsyncDisposable
    {
        private readonly HidFeatureReplyRules.Profile _profile = owner.Replies.Select(facts.Vendor, facts.Physical, logical, persistent);
        private readonly SemaphoreSlim _gate = HidEndpointGate.For(path);
        private readonly TimeSpan _rowDelay = owner.Retry.BatchDelay(paced);
        private SafeFileHandle? _handle;
        private int _transactionId = -1;
        private int _handleSequence = -1;
        private int _disposed;

        internal byte NextTransactionId()
        {
            ThrowIfDisposed();
            return owner._routing.NextSession(ref _transactionId);
        }

        internal void Prepare(byte[] request, ref int handleSequence, bool fresh = false)
        {
            var frame = owner.Frame;
            ref var transaction = ref request[frame.TransactionOffset];
            var route = owner._routing.Select(facts with
            {
                Class = request[frame.ClassOffset], Id = request[frame.IdOffset], Requested = transaction,
            });
            if (persistent && route.Scope != HidTransactionRules.SessionScope.Shared)
            {
                if (route.Scope == HidTransactionRules.SessionScope.Handle)
                    transaction = route.Apply(transaction, ref handleSequence);
                return;
            }

            // Distinct children share a sequence across opens without consuming the parent's counter.
            var key = route.Separate ? $"{path}#{logical:X4}" : path;
            var sequence = owner._transactionSequences.GetOrAdd(key, static _ => [-1]);
            transaction = route.Apply(transaction, ref sequence[0], fresh && !route.Separate);
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        internal Task OpenAsync(CancellationToken token) =>
            RunAsync(null, token, static (_, _, _) => Task.FromResult(true));

        private async Task<T> RunAsync<T>(byte[]? request, CancellationToken token,
            Func<SafeFileHandle, Action<Task>, Action, Task<T>> execute)
        {
            ThrowIfDisposed();
            var lease = owner._enterOperation(path);
            Task? pending = null;
            var acquired = false;
            var invalidate = false;
            try
            {
                await _gate.WaitAsync(token).ConfigureAwait(false);
                acquired = true;
                ThrowIfDisposed();
                token.ThrowIfCancellationRequested();
                if (request is not null && _profile.DrainReadMs != 0 && owner.Retry.IsRead(request))
                {
                    await HidEndpointGate.DrainAsync(path, _profile.DrainReadMs, token).ConfigureAwait(false);
                    if (HidEndpointGate.IsNativeCallPending(path)) throw owner._failure(Failure.PendingRead, string.Empty);
                }
                else HidEndpointGate.ThrowIfNativeCallPending(path);

                if (!persistent && request is not null)
                {
                    if (_profile.OverrideReportId is { } id) request[0] = id;
                    if (_profile.DedicatedSequence)
                    {
                        var counter = owner._dedicatedSequences.GetOrAdd(path, static _ => [-1]);
                        request[owner.Frame.TransactionOffset] = owner._routing.Next(ref counter[0]);
                    }
                    else Prepare(request, ref _handleSequence, fresh: true);
                }
                if (_handle is null)
                {
                    _handle = await (openHandle is null ? OpenHandleAsync(path, token) : openHandle(token)).ConfigureAwait(false);
                    _handleSequence = -1;
                }
                if (persistent && request is not null) Prepare(request, ref _handleSequence);
                return await execute(_handle, task => pending = task, () => invalidate = true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or NotSupportedException)
            {
                if (request is not null && (!persistent || invalidate))
                    diagnostic?.Invoke(request, $"{(persistent ? "session invalidated" : "failed")}: {ex.GetType().Name}: {ex.Message}");
                throw;
            }
            finally
            {
                if (acquired && (!persistent || invalidate || pending is not null)) pending = CloseHandle(pending);
                // An admitted operation must outlive a worker that ignored cancellation.
                // Do not try to acquire a new lease after a maintenance drain has begun.
                if (pending is not null) HidEndpointGate.TrackPendingCall(path, pending, lease);
                else lease.Dispose();
                if (acquired) _gate.Release();
            }
        }

        internal Task SendAsync(ReadOnlyMemory<byte> request, CancellationToken token)
        {
            var report = Copy(request);
            return RunAsync(report, token, (handle, onPending, _) => CancellableNativeCall.RunAsync(() =>
            {
                var result = (transfer ?? HidFeatureIo.Transfer)(handle, report, true);
                if (!result.Success) throw new Win32Exception(result.Error, "HID feature handshake failed.");
                return true;
            }, NativeCallTimeout, token, onPending));
        }

        internal Task<byte[]> QueryPreparedFastAsync(ReadOnlyMemory<byte> request, TimeSpan deviceWait,
            byte responseReportId, CancellationToken token, bool allowRemainingPacketsMismatch = false) =>
            QueryAsync(Copy(request), deviceWait, responseReportId, token, allowRemainingPacketsMismatch, directIo: true);

        internal Task<byte[]> QueryAsync(byte[] request, TimeSpan deviceWait, byte responseReportId,
            CancellationToken token, bool allowRemainingPacketsMismatch = false, bool directIo = false) =>
            RunAsync(request, token, (handle, onPending, invalidate) =>
            {
                var reportId = _profile.OverrideReportId ?? responseReportId;
                if (directIo)
                    return CancellableNativeCall.RunAsync(workerToken => owner.ExchangeOnHandleAsync(handle, request,
                        deviceWait, reportId, workerToken, allowRemainingPacketsMismatch, _profile, directIo: true,
                        featureIo: transfer, invalidate: invalidate).GetAwaiter().GetResult(), NativeCallTimeout, token, onPending);
                return owner.ExchangeOnHandleAsync(handle, request, deviceWait, reportId, token,
                    allowRemainingPacketsMismatch, _profile, diagnostic: persistent || diagnostic is null ? null :
                        message => diagnostic(request, message), onPending: onPending, featureIo: transfer, invalidate: invalidate);
            });

        internal async Task SendBatchAsync(IReadOnlyList<byte[]> requests, TimeSpan delay, CancellationToken token)
        {
            ValidateBatch(requests);
            using var lease = owner._enterOperation(path);
            // Freeze every row before the first write. The caller may reuse its buffers while the gate is busy.
            var frame = owner.Frame;
            var batch = requests.Select(row =>
            {
                var size = row[frame.SizeOffset];
                var request = frame.Encode(row[frame.TransactionOffset], new(size, row[frame.ClassOffset], row[frame.IdOffset]),
                    row.AsSpan(frame.PayloadOffset, size));
                return (request, responseId: persistent ? row[0] : (byte)0);
            }).ToArray();
            foreach (var (request, responseId) in batch)
                await QueryAsync(request, delay, responseId, token, allowRemainingPacketsMismatch: true).ConfigureAwait(false);
        }

        internal Task SendBatchFastAsync(IReadOnlyList<byte[]> requests, TimeSpan deviceWait, CancellationToken token)
        {
            ValidateBatch(requests);
            // One bounded worker owns the entire frame. It may retain these buffers after a timeout.
            var rows = requests.Select(row => row.ToArray()).ToArray();
            return RunAsync(null, token, (handle, onPending, invalidate) => CancellableNativeCall.RunAsync(workerToken =>
            {
                foreach (var row in rows.AsSpan(0, rows.Length - 1))
                {
                    workerToken.ThrowIfCancellationRequested();
                    Prepare(row, ref _handleSequence);
                    var result = (transfer ?? HidFeatureIo.Transfer)(handle, row, true);
                    if (!result.Success) throw new Win32Exception(result.Error, "An HID frame report was rejected.");
                    if (_rowDelay > TimeSpan.Zero) WaitAsync(_rowDelay, directIo: true, workerToken).GetAwaiter().GetResult();
                }
                workerToken.ThrowIfCancellationRequested();
                var last = rows[^1];
                Prepare(last, ref _handleSequence);
                return owner.ExchangeOnHandleAsync(handle, last, deviceWait, last[0], workerToken,
                    allowRemainingPacketsMismatch: true, _profile, directIo: true, featureIo: transfer,
                    invalidate: invalidate).GetAwaiter().GetResult();
            }, NativeCallTimeout, token, onPending));
        }

        private byte[] Copy(ReadOnlyMemory<byte> request)
        {
            ThrowIfDisposed();
            return owner.Snapshot(request);
        }

        private void ValidateBatch(IReadOnlyList<byte[]> requests)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(requests);
            if (requests.Count == 0 || requests.Any(row => row.Length != owner.Frame.Length))
                throw new ArgumentException($"Expected a nonempty batch of {owner.Frame.Length}-byte HID reports.", nameof(requests));
        }

        private Task? CloseHandle(Task? pending)
        {
            if (_handle is not { } handle) return pending;
            _handle = null;
            if (pending is { IsCompleted: false })
                return pending.ContinueWith(_ => handle.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            handle.Dispose();
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try { _ = CloseHandle(null); }
            finally { _gate.Release(); }
        }
    }
}
