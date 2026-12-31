using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// One long-lived interrupt channel per open collection. The endpoint gate covers the entire
// transaction, including any separate control read and any explicitly requested resends.
internal sealed class HidDuplexSession : IAsyncDisposable
{
    private readonly IHidDuplexChannel _channel;
    private readonly SemaphoreSlim _gate;
    private readonly string _path, _closed;
    private readonly int _inputLength, _beforeWriteMs;
    private readonly TimeSpan _writeInterval;
    private DateTimeOffset _lastWrite;
    private volatile bool _disposed;
    private readonly Func<string, IDisposable> _enterOperation;
    private Task? _pendingControl;

    internal HidDuplexSession(string path, int inputLength, string closed, Func<string, IDisposable> enterOperation,
        Func<string, int, IHidDuplexChannel>? open, int beforeWriteMs = 0, int writeIntervalMs = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _inputLength = inputLength;
        _closed = closed;
        _beforeWriteMs = beforeWriteMs;
        _writeInterval = TimeSpan.FromMilliseconds(writeIntervalMs);
        _gate = HidEndpointGate.For(path);
        _enterOperation = enterOperation;
        using var lease = enterOperation(path);
        HidEndpointGate.ThrowIfNativeCallPending(path);
        _channel = open is null ? new HidDuplexChannel(path, inputLength) : open(path, inputLength);
    }

    internal Task<byte[]?> QueryAsync(byte[] report, Func<byte[], byte[]?> extract, TimeSpan timeout, CancellationToken token) =>
        ExchangeAsync(report, token, async (_, _) =>
            new(await ReceiveAsync(extract, timeout, token, finishBatch: true).ConfigureAwait(false)));

    internal async Task<byte[]?> ExchangeAsync(byte[] report, CancellationToken token,
        Func<byte[], int, ValueTask<HidReply>>? afterWrite = null, int sends = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var request = report.ToArray();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        IDisposable? lease = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfControlInterrupted();
            HidEndpointGate.ThrowIfNativeCallPending(_path);
            lease = _enterOperation(_path);
            var engine = new HidReportEngine(sends, 1);
            byte[]? result = null;
            async ValueTask<HidReply> Attempt()
            {
                // A fixed pre-command delay precedes the drain; minimum inter-write spacing follows it.
                if (_beforeWriteMs > 0) await Task.Delay(_beforeWriteMs, token).ConfigureAwait(false);
                while (_channel.Reports.TryRead(out _)) { token.ThrowIfCancellationRequested(); }
                if (_writeInterval > TimeSpan.Zero)
                {
                    var remaining = _writeInterval - (DateTimeOffset.UtcNow - _lastWrite);
                    if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token).ConfigureAwait(false);
                    _lastWrite = DateTimeOffset.UtcNow;
                }
                await _channel.WriteAsync(request, token).ConfigureAwait(false);
                if (afterWrite is null) return new([]);
                var reply = await afterWrite(request, engine.Attempt).ConfigureAwait(false);
                if (reply.Resend) return reply;
                // A terminal timeout is distinct from a valid empty payload. Only an explicit
                // SendAgain may repeat the output, even on channels which allow several sends.
                result = reply.Data;
                return new(result ?? []);
            }
            await engine.ExchangeAsync(null, Attempt, token).ConfigureAwait(false);
            return result;
        }
        finally
        {
            // A driver may still own the write buffer or status read when the caller stops waiting.
            if (lease is not null && (_pendingControl ?? _channel.WriteCompletion) is { IsCompleted: false } worker)
                HidEndpointGate.TrackPendingCall(_path, worker, lease);
            else lease?.Dispose();
            _gate.Release();
        }
    }

    // Arm the deadline only after the write and any status phase. Unsolicited reports do not
    // consume a fixed poll allowance or reset the deadline. Caller cancellation is never a miss.
    internal async ValueTask<byte[]?> ReceiveAsync(Func<byte[], byte[]?> extract, TimeSpan timeout, CancellationToken token,
        bool finishBatch = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var input = _channel.Reports;
        var inBatch = false;
        HidReply Take() => input.TryRead(out var data) ? new(extract(data)) : HidReply.ReadAgain;
        async ValueTask<HidReply> Next()
        {
            if (!input.TryPeek(out _))
            {
                inBatch = false;
                if (!await input.WaitToReadAsync(deadline.Token).ConfigureAwait(false)) throw new IOException(_closed);
            }
            inBatch = true;
            return Take();
        }
        try { return await HidReportEngine.ReceiveUntilCancelledAsync(Next, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // A slow matcher can outlive the wait deadline with a valid ACK already queued behind
            // unrelated input. Finish that batch only; never block or chase newly arriving reports.
            if (!finishBatch || !inBatch || !deadline.IsCancellationRequested || !input.CanCount) return null;
            var ready = input.Count;
            return ready == 0 ? null : new HidReportEngine(1, ready).Exchange(null, Take, token);
        }
    }

    internal async ValueTask<byte[]?> ReadControlAsync(byte reportId, TimeSpan timeout, CancellationToken token)
    {
        var input = new byte[_inputLength];
        input[0] = reportId;
        try
        {
            var success = await CancellableNativeCall.RunAsync(ct => _channel.ReadControl(input, ct), timeout, token,
                pending => _pendingControl = pending).ConfigureAwait(false);
            return success ? input : null;
        }
        catch (TimeoutException)
        {
            ThrowIfControlInterrupted();
            return null;
        }
    }

    private void ThrowIfControlInterrupted()
    {
        if (_pendingControl is not null) throw new IOException("HID session cannot be reused after an unfinished status call.");
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _channel.DisposeAsync();
    }
}
