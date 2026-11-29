using System.Runtime.InteropServices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>One pending command per native controller, shared by battery reads and the device page.</summary>
internal sealed class WindowsGipHeadsetEndpoint(
    ushort productId,
    Action<byte[]> send,
    Func<bool> isConnected)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disconnected = new();
    private PendingReply? _pending;

    internal ushort ProductId { get; } = productId;
    internal bool IsConnected => !_disconnected.IsCancellationRequested && isConnected();
    internal IRazerGipHeadsetTransport OpenTransport() => new Lease(this);
    internal void Disconnect() => _disconnected.Cancel();

    internal void Receive(byte messageId, byte[] report)
    {
        if (messageId != RazerGipHeadsetProtocol.ResponseMessageId) return;
        var pending = Volatile.Read(ref _pending);
        if (pending is not null && report.Length == RazerGipHeadsetProtocol.FrameLength && pending.Matches(report))
            pending.Completion.TrySetResult((byte[])report.Clone());
    }

    private async Task<byte[]> QueryAsync(
        byte[] frame, Func<byte[], bool> matches, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (frame.Length != RazerGipHeadsetProtocol.FrameLength)
            throw new ArgumentException("A GIP headset command must contain exactly 60 bytes.", nameof(frame));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disconnected.Token);
        deadline.CancelAfter(timeout);
        var entered = false;
        try
        {
            await _gate.WaitAsync(deadline.Token).ConfigureAwait(false);
            entered = true;
            if (!IsConnected) throw new IOException("The Xbox headset controller is disconnected.");
            var pending = new PendingReply(matches);
            Volatile.Write(ref _pending, pending);
            // Keep the native send inside the operation's lifetime; never abandon it on a timeout.
            await Task.Run(() => send(frame), deadline.Token).ConfigureAwait(false);
            return await pending.Completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (_disconnected.IsCancellationRequested)
                throw new IOException("The Xbox headset controller disconnected during a command.");
            throw new TimeoutException("GIP command did not answer before the deadline.");
        }
        catch (COMException exception)
        {
            throw new IOException("Windows could not send the Xbox headset command.", exception);
        }
        finally
        {
            if (entered)
            {
                Volatile.Write(ref _pending, null);
                _gate.Release();
            }
        }
    }

    private sealed class PendingReply(Func<byte[], bool> matches)
    {
        internal Func<byte[], bool> Matches { get; } = matches;
        internal TaskCompletionSource<byte[]> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(WindowsGipHeadsetEndpoint endpoint) : IRazerGipHeadsetTransport
    {
        private readonly CancellationTokenSource _stop = new();
        private int _disposed;

        public async Task<byte[]> QueryAsync(
            byte[] frame, Func<byte[], bool> matches, TimeSpan timeout, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
            return await endpoint.QueryAsync(frame, matches, timeout, operation.Token).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _stop.Cancel();
                _stop.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
