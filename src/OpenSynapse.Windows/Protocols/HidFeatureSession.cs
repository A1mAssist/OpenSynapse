using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal interface IHidReportTransport : IAsyncDisposable
{
    Task SendAsync(byte[] report, CancellationToken cancellationToken);
    Task<byte[]?> QueryAsync(byte[] report, byte[] expectedHeader, CancellationToken cancellationToken);
    Task<byte?> SendAndReadStatusAsync(byte[] report, CancellationToken cancellationToken) =>
        Task.FromException<byte?>(new NotSupportedException("This channel has no separate control status report."));
}

internal interface IHidFeatureChannel : IDisposable
{
    void Send(byte[] report);
    byte[] Read();
}

// A physical collection has one reply buffer, even if several services open separate handles.
// Keep the gate from transaction assignment through the final poll. A poll never reissues a write.
internal sealed class HidFeatureSession : IHidReportTransport
{
    private readonly HidFeatureRoute _route;
    private readonly IHidFeatureChannel _io;
    private readonly SemaphoreSlim _gate;
    private readonly string? _path;
    private readonly Func<IDisposable>? _enterOperation;
    private byte _counter;
    private bool _disposed;
    private Task? _pending;

    internal static HidFeatureSession Open(HidFeatureRoute route, string path, Func<IDisposable> enterOperation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var maintenance = enterOperation();
        HidEndpointGate.ThrowIfNativeCallPending(path);
        return new(route, new NativeChannel(path, route.Profile.Frame), path, enterOperation);
    }

    internal HidFeatureSession(HidFeatureRoute route, IHidFeatureChannel io, string? path = null,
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

    private async Task<byte[]?> ExchangeAsync(byte[] report, byte[]? selectors, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is not null) throw new IOException("The session cannot be reused after an unfinished HID call.");
            if (_path is not null) HidEndpointGate.ThrowIfNativeCallPending(_path);
            var lease = _enterOperation?.Invoke();
            try
            {
                var request = _route.Prepare(report, ref _counter);
                await RunNativeAsync(() => { _io.Send(request); return true; }, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (selectors is null && _route.CanSkipReply(request)) return null;
                return await ReadReplyAsync(request, selectors ?? [], cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Transfer this already-admitted operation, even if a maintenance drain began during I/O.
                if (_path is not null && _pending is { } worker) HidEndpointGate.TrackPendingCall(_path, worker, lease!);
                else lease?.Dispose();
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<byte[]?> ReadReplyAsync(byte[] request, byte[] selectors, CancellationToken cancellationToken)
    {
        var profile = _route.Profile;
        using var deadline = profile.SharedDeadline ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        deadline?.CancelAfter(profile.Polling.Timeout);
        var token = deadline?.Token ?? cancellationToken;
        try
        {
            var result = await profile.Polling.PollAsync(() => RunNativeAsync(_io.Read, token),
                reply => _route.Extract(request, reply, selectors), token).ConfigureAwait(false);
            if (result is null && profile.RequiredReply)
                throw new InvalidOperationException("No matching successful HID acknowledgement.");
            return result;
        }
        catch (OperationCanceledException) when (!profile.RequiredReply && deadline?.IsCancellationRequested == true &&
            !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<T> RunNativeAsync<T>(Func<T> call, CancellationToken cancellationToken)
    {
        try
        {
            return await CancellableNativeCall.RunAsync(call, _route.Profile.Polling.Timeout, cancellationToken,
                pending => _pending = pending).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new IOException("HID Feature call timed out.", exception);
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

    private sealed class NativeChannel(string path, HidSizedFrame frame) : IHidFeatureChannel
    {
        private readonly SafeFileHandle _handle = HidFeatureIo.OpenReadWrite(path, "Could not open the HID Feature channel.");
        public void Send(byte[] report) => HidFeatureIo.Write(_handle, report);
        public byte[] Read() => HidFeatureIo.Read(_handle, frame.Length, frame.ReportId);
        public void Dispose() => _handle.Dispose();
    }
}
