#if DEBUG
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static async Task VerifyFeatureEndpointLifetimeAsync()
    {
        static async Task<T> Reject<T>(Task task) where T : Exception
        {
            try { await task; }
            catch (T ex) { return ex; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }

        var handles = new List<SafeFileHandle>();
        var writes = new List<byte[]>();
        var reads = new List<byte>();
        var stale = false;
        var busy = false;
        Action? block = null;
        Task<SafeFileHandle> Open(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            handles.Add(new(IntPtr.Zero, false));
            return Task.FromResult(handles[^1]);
        }
        (bool, int) Transfer(SafeFileHandle handle, byte[] report, bool write)
        {
            Check(!handle.IsClosed && handle == handles[^1], "only the current mock handle may own a report");
            if (write)
            {
                writes.Add(report.ToArray());
                block?.Invoke();
            }
            else
            {
                reads.Add(report[0]);
                writes[^1].CopyTo(report, 0);
                report[1] = busy ? (byte)1 : (byte)2;
                if (stale) report[2] ^= 1;
            }
            return (true, 0);
        }
        HidFeaturePipeline.Endpoint Bind(string endpoint, bool persistent = false) =>
            RazerFeatureTransport.Pipeline.Bind(endpoint, null, persistent, openHandle: Open, transfer: Transfer);

        var oneShot = $"VID_1532&PID_054A#{Guid.NewGuid():N}";
        var path = $"VID_1532&PID_00A4#{Guid.NewGuid():N}";
        var control = GoldenFeature(0x12, "010B0901");
        var set = GoldenFeature(0x12, "020704");
        var rows = new[] { control, set };
        await using var temporary = Bind(oneShot);
        var gate = HidEndpointGate.For(oneShot);
        var queuedRows = new[] { control.ToArray(), set.ToArray() };
        await gate.WaitAsync();
        Task batch;
        try
        {
            batch = temporary.SendBatchAsync(queuedRows, TimeSpan.Zero, default);
            control.CopyTo(queuedRows[1], 0);
        }
        finally { gate.Release(); }
        await batch;
        Check(writes[1].AsSpan(3).SequenceEqual(set.AsSpan(3)), "queued batch retains the original second command");
        Check(handles.Count == 2 && handles.All(h => h.IsClosed) && writes[0][2] == 0 && writes[1][2] == 1 &&
            writes.All(row => row[0] == 7) && reads.SequenceEqual(new byte[] { 7, 7 }),
            "short-lived handles keep the path counter, report override and every acknowledgement");

        await using var session = Bind(path, persistent: true);
        await session.OpenAsync(default);
        await session.SendAsync(control, default);
        await session.SendBatchAsync(rows, TimeSpan.Zero, default);
        await session.SendBatchFastAsync(rows, TimeSpan.Zero, default);
        Check(handles.Count == 3 && !handles[^1].IsClosed && reads.Count == 5 && writes.Count == 7 &&
            writes.Skip(2).Select(r => r[2]).SequenceEqual(new byte[] { 0xE0, 0xE1, 0xE2, 0xE3, 0xE4 }) &&
            control[2] == 0x12 && set[2] == 0x12, "handshake, acknowledged batch and final-only batch share one handle");

        stale = true;
        await Reject<RazerReportMismatchException>(session.QueryPreparedFastAsync(set, TimeSpan.Zero, 0, default));
        Check(handles[^1].IsClosed && writes.Count == 8 && reads.Count == 15, "lost setter receipt invalidates without replay");
        busy = true;
        var timeout = await Reject<RazerDeviceTimeoutException>(session.QueryAsync(control.ToArray(), TimeSpan.Zero, 0, default));
        Check(timeout.RequiresSessionReopen && handles.Count == 4 && handles[^1].IsClosed && writes[^1][2] == 0xE0 &&
            writes.Count == 9, "stale busy on a new handle triggers another reset without replaying the control");
        stale = false;
        timeout = await Reject<RazerDeviceTimeoutException>(session.QueryPreparedFastAsync(control, TimeSpan.Zero, 0, default));
        Check(timeout.IsRetryableBusy && !timeout.RequiresSessionReopen && !handles[^1].IsClosed && writes.Count == 10,
            "a current busy receipt keeps the session");
        busy = false;

        // Simulate a driver that holds the first row beyond the native cancellation grace.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        block = () => { started.TrySetResult(); if (!release.Task.Wait(limit)) throw new TimeoutException(); };
        using var cancel = new CancellationTokenSource();
        var held = handles[^1];
        await using var peer = Bind(path);
        var sending = session.SendBatchFastAsync(rows, TimeSpan.Zero, cancel.Token);
        try
        {
            await started.Task.WaitAsync(limit);
            var queued = peer.QueryAsync(set.ToArray(), TimeSpan.Zero, 0, default);
            Check(!queued.IsCompleted && handles.Count == 5, "one-shot and persistent operations share one gate");
            var draining = RazerPeripheralFirmwareMaintenance.BeginAsync(0x00A4, path);
            cancel.Cancel();
            await Reject<OperationCanceledException>(sending);
            await Reject<IOException>(queued);
            await session.DisposeAsync();
            Check(!draining.IsCompleted && HidEndpointGate.IsNativeCallPending(path) && !held.IsClosed,
                "the unfinished native worker retains its handle and maintenance lease");
            release.TrySetResult();
            using (await draining.WaitAsync(limit))
                await Reject<RazerPeripheralFirmwareMaintenanceException>(peer.QueryAsync(set.ToArray(), TimeSpan.Zero, 0, default));
            block = null;
            await peer.QueryAsync(set.ToArray(), TimeSpan.Zero, 0, default);
            Check(held.IsClosed && handles.Count == 6 && writes.Count == 12 && writes[^1][2] == 0xE0,
                "the cancelled frame cannot issue a late final row; the next handle starts fresh");
        }
        finally { release.TrySetResult(); }
    }
}
#endif
