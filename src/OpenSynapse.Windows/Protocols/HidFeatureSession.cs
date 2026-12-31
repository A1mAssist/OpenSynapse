using System.ComponentModel;

namespace OpenSynapse.Windows.Protocols;

internal interface IHidReportTransport : IAsyncDisposable
{
    Task SendAsync(byte[] report, CancellationToken cancellationToken);
    Task<byte[]?> QueryAsync(byte[] report, byte[] expectedHeader, CancellationToken cancellationToken);
    Task<byte?> SendAndReadStatusAsync(byte[] report, CancellationToken cancellationToken) =>
        Task.FromException<byte?>(new NotSupportedException("This channel has no separate control status report."));
}

// A physical collection has one reply buffer, even if several services open separate handles.
// Keep the gate from transaction assignment through the final poll. A poll never reissues a write.
internal sealed class HidFeatureSession : IHidReportTransport
{
    private readonly HidSessionRoute _route;
    private readonly IHidFeatureChannel _io;
    private readonly SemaphoreSlim _gate;
    private readonly string? _path;
    private readonly Func<IDisposable>? _enterOperation;
    private byte _counter;
    private bool _disposed, _featureOnly, _connected;
    private Exception? _interrupted;
    private Task? _pending;

    internal static HidFeatureSession Open(HidSessionRoute route, string path, Func<IDisposable> enterOperation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var maintenance = enterOperation();
        HidEndpointGate.ThrowIfNativeCallPending(path);
        return new(route, new HidFeatureChannel(path, route.ReadLength, route.ReportId), path, enterOperation);
    }

    internal HidFeatureSession(HidSessionRoute route, IHidFeatureChannel io, string? path = null,
        Func<IDisposable>? enterOperation = null)
    {
        if ((path is null) != (enterOperation is null))
            throw new ArgumentException("A physical endpoint requires a maintenance lease.");
        _route = route;
        _io = io;
        _path = path;
        _enterOperation = enterOperation;
        _gate = path is null ? new(1, 1) : HidEndpointGate.For(path);
    }

    public Task SendAsync(byte[] report, CancellationToken cancellationToken) =>
        ExchangeAsync(report, null, cancellationToken);

    public Task<byte[]?> QueryAsync(byte[] report, byte[] expectedHeader, CancellationToken cancellationToken) =>
        ExchangeAsync(report, expectedHeader ?? throw new ArgumentNullException(nameof(expectedHeader)), cancellationToken);

    private Task<byte[]?> ExchangeAsync(byte[] report, byte[]? selectors, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        // Snapshot caller memory now, but allocate a transaction only after admission under the gate.
        var request = report.ToArray();
        var expected = selectors?.ToArray();
        return WithChannelAsync(async () =>
        {
            _route.Prepare(request, ref _counter);
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
            var writeOnly = expected is null && _route.CanSkipReply(request);
            // A setter is sent once even when queries have a whole-exchange retry budget.
            if (writeOnly || _route.Deadline != HidDeadline.Exchange)
            {
                await SendRequestAsync(request, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (writeOnly) return null;
            }
            return await ReadReplyAsync(request, expected ?? [], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    internal Task SendOutputAsync(byte[] report, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Length != _route.Auxiliary?.OutputLength)
            throw new ArgumentException("Invalid output report for this HID session.", nameof(report));
        var copy = report.ToArray();
        return WithChannelAsync(async () =>
        {
            await ConnectAsync(token).ConfigureAwait(false);
            await WriteOutputAsync(copy, token).ConfigureAwait(false);
            return null;
        }, token);
    }

    internal Task<byte[]?> ReadStatusAsync(CancellationToken token) => WithChannelAsync(async () =>
    {
        var input = _route.Auxiliary ?? throw new NotSupportedException("No HID control input report.");
        await ConnectAsync(token).ConfigureAwait(false);
        return await input.Polling.PollAsync(null,
            () => RunNativeAsync(_ => _io.ReadInput(input.InputLength, input.InputId), token, input.Polling.Timeout),
            input.Extract, token).ConfigureAwait(false);
    }, token);

    private async Task ConnectAsync(CancellationToken token)
    {
        if (_connected || _route.Auxiliary is not { } control) return;
        await WriteOutputAsync(control.Handshake, token).ConfigureAwait(false);
        _connected = true;
    }

    private Task WriteOutputAsync(byte[] report, CancellationToken token) => RunNativeAsync(worker =>
    {
        worker.ThrowIfCancellationRequested();
        _io.WriteOutput(report);
        return true;
    }, token);

    private async Task<byte[]?> WithChannelAsync(Func<Task<byte[]?>> execute, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is not null || _interrupted is not null)
                throw new IOException("Reopen the HID session after an interrupted native call.", _interrupted);
            if (_path is not null) HidEndpointGate.ThrowIfNativeCallPending(_path);
            var lease = _enterOperation?.Invoke();
            try { return await execute().ConfigureAwait(false); }
            finally
            {
                // Transfer this already-admitted operation, even if a maintenance drain began during I/O.
                if (_path is not null && _pending is { } worker) HidEndpointGate.TrackPendingCall(_path, worker, lease!);
                else lease?.Dispose();
            }
        }
        finally { _gate.Release(); }
    }

    private Task<bool> SendRequestAsync(byte[] request, CancellationToken token) => RunNativeAsync(worker =>
    {
        worker.ThrowIfCancellationRequested();
        if (!_featureOnly && _route.UseStream(request))
        {
            try { _io.WriteOutput(request); return true; }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 87 && _route.FallbackOnInvalidParameter)
            {
                _featureOnly = true;
                // A late ERROR_INVALID_PARAMETER must not start another write after cancellation.
                worker.ThrowIfCancellationRequested();
            }
        }
        _io.Send(request);
        return true;
    }, token);

    private async Task<byte[]?> ReadReplyAsync(byte[] request, byte[] selectors, CancellationToken cancellationToken)
    {
        using var deadline = _route.Deadline == HidDeadline.Call ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline?.CancelAfter(_route.Polling.Timeout);
        var token = deadline?.Token ?? cancellationToken;
        try
        {
            var result = await _route.Polling.PollAsync(
                _route.Deadline == HidDeadline.Exchange ? () => new(SendRequestAsync(request, token)) : null,
                () => RunNativeAsync(_ => _io.Read(), token), reply => _route.Extract(request, reply, selectors), token)
                .ConfigureAwait(false);
            if (result is null && _route.RequiredReply)
                throw new InvalidOperationException("No matching successful HID acknowledgement.");
            return result;
        }
        catch (OperationCanceledException) when (!_route.RequiredReply && deadline?.IsCancellationRequested == true &&
            !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<T> RunNativeAsync<T>(Func<CancellationToken, T> call, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        try
        {
            return await CancellableNativeCall.RunAsync(call, timeout ?? _route.Polling.Timeout, cancellationToken,
                pending => _pending = pending).ConfigureAwait(false);
        }
        catch (TimeoutException exception) when (_route.Interruption != HidInterruption.Timeout)
        {
            if (_route.Interruption == HidInterruption.Reopen) _interrupted = exception;
            throw new IOException("HID Feature call timed out.", exception);
        }
        catch (OperationCanceledException exception) when (_route.Interruption == HidInterruption.Reopen)
        {
            _interrupted = exception;
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_pending is { IsCompleted: false } pending)
                _ = pending.ContinueWith(_ => _io.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else _io.Dispose();
        }
        finally { _gate.Release(); }
    }
}
