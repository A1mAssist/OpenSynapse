#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    // Simulates a driver that ignores CancelSynchronousIo. No handle is opened.
    private sealed class BlockedFeatureIo : IHidFeatureChannel
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Send(byte[] report)
        {
            Started.TrySetResult();
            if (!Release.Task.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }
        public byte[] Read() => throw new InvalidOperationException("Unexpected poll.");
        public void Dispose() => Closed.TrySetResult();
    }

    private static async Task VerifyFeatureSessionLifetimeAsync()
    {
        static async Task Reject<T>(Task operation) where T : Exception
        {
            try { await operation; }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }

        var path = $"qa-feature-{Guid.NewGuid():N}";
        IDisposable Enter() => RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(path);
        var io = new BlockedFeatureIo();
        var peer = new MakoXQaIo();
        var connect = RazerProtocol40HeadsetProtocol.CreateConnect();
        var frame = RazerMakoXProtocol.SetFrame(new byte[30]);
        using var cancel = new CancellationTokenSource();
        await using var writer = new HidFeatureSession(RazerMxicWire.For(0x05B9).Feature!, io, path, Enter);
        await using var other = new HidFeatureSession(RazerMakoXProtocol.Route, peer, path, Enter);
        var sending = writer.SendAsync(connect, cancel.Token);
        var timeout = TimeSpan.FromSeconds(4);
        try
        {
            await io.Started.Task.WaitAsync(timeout);
            var waiting = other.SendAsync(frame, default);
            Check(!waiting.IsCompleted, "different profiles must share the physical endpoint gate");
            var draining = RazerPeripheralFirmwareMaintenance.BeginAsync(0x05B9, path);
            cancel.Cancel();
            await Reject<OperationCanceledException>(sending);
            await Reject<IOException>(waiting);
            await Reject<IOException>(writer.SendAsync(connect, default));
            await writer.DisposeAsync();
            Check(!io.Closed.Task.IsCompleted && !draining.IsCompleted && peer.Request.Length == 0 &&
                HidEndpointGate.IsNativeCallPending(path), "pending I/O owns the handle, endpoint and maintenance lease");
            io.Release.TrySetResult();
            using (await draining.WaitAsync(timeout))
            {
                await io.Closed.Task.WaitAsync(timeout);
                await Reject<RazerPeripheralFirmwareMaintenanceException>(other.SendAsync(frame, default));
            }
            await other.SendAsync(frame, default);
            Check(peer.Request[2] == 0x61 && peer.Reads == 0 && frame[2] == 1,
                "drained endpoint reopens without consuming rejected transactions or changing its template");

            var read = RazerMakoXProtocol.GetBrightness();
            peer.Payload = [0, 0, 127];
            var gate = HidEndpointGate.For(path);
            await gate.WaitAsync();
            Task<byte[]?> queued;
            try
            {
                queued = other.QueryAsync(read.Report, read.Header, default);
                read.Report[0] ^= 1;
                read.Header[0] ^= 1;
            }
            finally { gate.Release(); }
            Check(await queued is [127] && peer.Request[2] == 0x62, "a queued query owns the frame and selectors");
        }
        finally { io.Release.TrySetResult(); }
    }
}
#endif
