#if DEBUG
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Mxic = OpenSynapse.Windows.Protocols.RazerMxicHeadsetProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private sealed class DuplexQaChannel : IHidDuplexChannel
    {
        private readonly Channel<byte[]> _input = Channel.CreateUnbounded<byte[]>();
        public ChannelReader<byte[]> Reports => _input.Reader;
        internal List<byte[]> Writes { get; } = [];
        internal Queue<byte?> Statuses { get; } = [];
        internal int Length, Opens, Closes;
        internal Action? Written, ReadingStatus;
        public Task WriteCompletion { get; set; } = Task.CompletedTask;
        internal IHidDuplexChannel Open(string path, int length)
        {
            Opens++;
            Length = length;
            return this;
        }
        internal void Reply(byte[] data) => _input.Writer.TryWrite(data);
        public Task WriteAsync(byte[] report, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Writes.Add(report);
            Written?.Invoke();
            return Task.CompletedTask;
        }
        public bool ReadControl(byte[] report, CancellationToken token)
        {
            Check(report.Length == Length && report[0] == Writes[^1][0], "control read length and ID");
            ReadingStatus?.Invoke();
            if (Statuses.Dequeue() is not byte status) return false;
            report[1] = status;
            return true;
        }
        public ValueTask DisposeAsync()
        {
            Closes++;
            _input.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task VerifyDuplexSessionAsync()
    {
        var path = $"duplex-qa-{Guid.NewGuid():N}";
        var io = new DuplexQaChannel();
        var diagnostics = new List<string>();
        var audio = new RazerHeadsetHidTransport(path, diagnostics.Add, 65, io.Open);
        var tx = new byte[64];
        var valid = new byte[65];
        valid[0] = 2;
        try
        {
            io.Reply(valid); // stale but otherwise matching
            io.Written = () =>
            {
                io.Reply(valid[..63]);
                for (var i = 0; i < 128; i++) io.Reply(new byte[64]);
                io.Reply(valid);
            };
            var matches = 0;
            Check(await audio.QueryAsync(tx, b => { matches++; return b[0] == 2; }, default) == valid &&
                matches == 129 && io.Length == 65 && io.Writes.Count == 1 &&
                diagnostics.Count(s => s.StartsWith("Headset HID rejected response:")) == 3,
                "drain before sending; skip short packets; neither poll count nor diagnostics cap matching");
            io.Written = null;
            await audio.SendAsync(tx, default);
            Check(io.Writes.Count == 2 && io.Writes.All(report => report.SequenceEqual(tx)), "send without padding or polling");
            using var cancel = new CancellationTokenSource();
            var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            io.Written = () => sent.SetResult();
            var waiting = audio.QueryAsync(tx, _ => true, cancel.Token);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var queued = audio.SendAsync(tx, cancel.Token);
            cancel.Cancel();
            foreach (Task pending in new Task[] { waiting, queued })
            {
                try { await pending; throw new InvalidOperationException("Duplex cancellation was swallowed."); }
                catch (OperationCanceledException) { }
            }
            io.Written = () => io.Reply(valid[..64]);
            Check((await audio.QueryAsync(tx, _ => true, default))?.Length == 64 && io.Writes.Count == 4 &&
                diagnostics.All(s => !s.Contains("timeout")), "cancelled waiter never writes and a fresh query reuses the handle");
        }
        finally { await audio.DisposeAsync(); }
        Check(io is { Opens: 1, Closes: 1 }, "persistent audio handle lifetime");
        try { await audio.SendAsync(tx, default); throw new InvalidOperationException("Sent after dispose."); }
        catch (ObjectDisposedException) { }

        foreach (var length in new[] { 60, 61 })
        {
            var gip = new DuplexQaChannel();
            await using var transport = new RazerGipHeadsetTransport(path, length, gip.Open);
            var payload = tx[..60];
            payload[^1] = 0xA1;
            byte[] expected = length == 60 ? payload : [0x0F, .. payload];
            gip.Written = () =>
            {
                gip.Reply(expected[..^1]);
                if (length == 61) gip.Reply([0x10, .. payload]);
                gip.Reply([.. expected, 0xFF]);
            };
            var calls = 0;
            var reply = await transport.QueryAsync(payload, bytes => { calls++; return bytes[^1] == 0xA1; },
                TimeSpan.FromSeconds(1), default);
            Check(gip.Length == length && calls == 1 && reply.SequenceEqual(payload) && gip.Writes.Single().SequenceEqual(expected),
                "implicit and explicit GIP IDs, exact payload and rejected prefix");
            if (length == 60)
            {
                gip.Written = () => { gip.Reply(new byte[60]); gip.Reply(payload); };
                var batch = await transport.QueryAsync(payload, bytes =>
                {
                    if (bytes[^1] == 0xA1) return true;
                    Thread.Sleep(50); // The matching report is already queued when the wait deadline expires.
                    return false;
                }, TimeSpan.FromMilliseconds(20), default);
                Check(batch.SequenceEqual(payload), "finish a ready batch even if a callback outlives the wait deadline");
            }
            var sentCount = gip.Writes.Count;
            gip.Written = null;
            try
            {
                await transport.QueryAsync(payload, _ => true, TimeSpan.FromMilliseconds(10), default);
                throw new InvalidOperationException("Missing GIP timeout.");
            }
            catch (TimeoutException) { }
            await transport.SendAsync(payload, default);
            Check(gip.Writes.Count == sentCount + 2 && gip.Writes[^1].SequenceEqual(expected), "GIP timeout does not resend or poison the session");
        }

        var flash = new DuplexQaChannel();
        await using var oled = new RazerOledFlashTransport(path, open: flash.Open);
        flash.Written = () => { flash.Reply([5, 2]); flash.Reply([5, 2, .. tx.AsSpan(2)]); };
        var ack = await oled.ExchangeAsync(valid, b => b[0] == 5, default);
        Check(flash.Length == 64 && ack?.Length == 64 && flash.Writes.Single().SequenceEqual(valid), "flash requires a full ACK, no output repadding");

        var status = new DuplexQaChannel();
        await using var control = new RazerMxicHeadsetTransport(path, 55, open: status.Open);
        status.Statuses.Enqueue(1);
        status.Statuses.Enqueue(0x4F);
        status.Statuses.Enqueue(null);
        status.Statuses.Enqueue(5);
        status.Written = () => status.Reply([2, 0, 0x50, 0x49, 0, 0, 0, 0, 0, 0, 4, 0, 0x21, 1, 1, (byte)status.Writes.Count]);
        var battery = Mxic.CreateRequest(Mxic.GetBattery);
        var mutable = battery.ToArray();
        var header = Mxic.BatteryHeader.ToArray();
        var gate = HidEndpointGate.For(path);
        await gate.WaitAsync();
        Task<byte[]?> query;
        try
        {
            query = control.QueryAsync(mutable, header, default);
            mutable[0] ^= 1;
            header[0] ^= 1;
        }
        finally { gate.Release(); }
        Check(await query is [2] && status.Length == 64 && status.Writes.All(report => report.SequenceEqual(battery)) &&
            await control.QueryAsync(battery, Mxic.BatteryHeader, default) is [3], "retry only rejected statuses, drain stale payload, tolerate missing status");
        Check(await control.SendAndReadStatusAsync(battery, default) == 5 && status.Writes.Count == 4 && status.Statuses.Count == 0,
            "status-only writes do not retry or consume interrupt payloads");
        status.Written = () => status.Reply([2, 0xC0, 1, 1]);
        Check(await control.QueryRawAsync(tx, b => b is [2, 0xC0, 1, 1], default) is [2, 0xC0, 1, 1],
            "raw callback accepts short reports without issuing a control read");

        var fragments = new DuplexQaChannel();
        await using var stream = new RazerMxicHeadsetTransport(path, 64, false, open: fragments.Open);
        fragments.Written = () =>
        {
            fragments.Reply([1, 0, 14, 0x50, 0x49, 0, 0, 0, 0, 0, 0, 6, 0, 2, 1, 24, 8, 0, 0]);
            fragments.Reply([1, 0, 1, 7, 6]);
            fragments.Reply([1, 0, 2, 7, 6]);
        };
        Check(await stream.QueryAsync(Mxic.CreateRequest(Mxic.GetFirmware, reportId: 1), Mxic.FirmwareHeader, default)
            is [8, 7, 6] && fragments.Writes.Count == 1, "a valid continuation after a short fragment needs no resend");
        var wide = new byte[64];
        Convert.FromHexString("020260000000020780FF3E").CopyTo(wide, 0);
        for (var i = 3; i < 62; i++) wide[62] ^= wide[i];
        fragments.Written = () => fragments.Reply(wide);
        Check(await stream.QueryAsync(RazerProtocol40HeadsetProtocol.CreateGetBattery(), [], default) is [0xFF, 0x3E],
            "empty selectors request the wide reply layout");

        // A status read can ignore cancellation even after firmware maintenance starts draining.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        status.ReadingStatus = () => { started.TrySetResult(); if (!release.Task.Wait(limit)) throw new TimeoutException(); };
        status.Statuses.Enqueue(0x4F);
        using var stop = new CancellationTokenSource();
        var reading = control.SendAndReadStatusAsync(battery, stop.Token);
        try
        {
            await started.Task.WaitAsync(limit);
            var queued = oled.ExchangeAsync(valid, _ => true, default);
            Check(!queued.IsCompleted, "a second service cannot write the same collection during a status read");
            var draining = RazerPeripheralFirmwareMaintenance.BeginAsync(0x05B9, path);
            stop.Cancel();
            try { await reading; throw new InvalidOperationException("Control cancellation was swallowed."); }
            catch (OperationCanceledException) { }
            try { await queued; throw new InvalidOperationException("Flash raced a pending control read."); }
            catch (IOException) { }
            Check(!draining.IsCompleted && HidEndpointGate.IsNativeCallPending(path) && flash.Writes.Count == 1,
                "pending status retains the admitted lease and prevents writes from another session");
            release.SetResult();
            using (await draining.WaitAsync(limit))
            {
                try { await oled.ExchangeAsync(valid, _ => true, default); throw new InvalidOperationException("Write during maintenance."); }
                catch (RazerPeripheralFirmwareMaintenanceException) { }
            }
            try { await control.SendAsync(battery, default); throw new InvalidOperationException("Interrupted session reused."); }
            catch (IOException) { }
            Check(await oled.ExchangeAsync(valid, b => b[0] == 5, default) is not null && flash.Writes.Count == 2,
                "only the healthy peer resumes after maintenance");
        }
        finally { release.TrySetResult(); }

        var unfinished = new TaskCompletionSource();
        flash.WriteCompletion = unfinished.Task;
        flash.Written = () => throw new IOException("Simulated late write");
        try
        {
            try { await oled.ExchangeAsync(valid, _ => true, default); throw new InvalidOperationException("Lost write failure."); }
            catch (IOException) { }
            var draining = RazerPeripheralFirmwareMaintenance.BeginAsync(0x02B3, path);
            Check(!draining.IsCompleted && HidEndpointGate.IsNativeCallPending(path), "late write still owns the collection");
            unfinished.SetResult();
            using var maintenance = await draining.WaitAsync(limit);
            Check(!HidEndpointGate.IsNativeCallPending(path), "completed write releases maintenance");
        }
        finally { unfinished.TrySetResult(); }
    }
}
#endif
