#if DEBUG
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using ControlWire = OpenSynapse.Windows.Protocols.RazerCamyT1Protocol;
using StreamWire = OpenSynapse.Windows.Protocols.RazerKrakenBaseProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private sealed class OutputQaChannel(Action<byte[]> write, Func<byte[], int> read, Action close) : IHidOutputChannel
    {
        public void Write(byte[] report) => write(report);
        public int Read(byte[] buffer) => read(buffer);
        public void Dispose() => close();
    }

    private static void VerifyOutputTransport()
    {
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        var opens = new List<(uint Access, uint Flags)>();
        (SafeFileHandle, int) Denied(uint access, uint flags)
        {
            opens.Add((access, flags));
            return (new(IntPtr.Zero, false), 5);
        }
        Reject<Win32Exception>(() => HidOutputChannel.OpenWriter(HidOutputMethod.Stream, Denied));
        Check(opens is [(0x40000000, 0)], "stream writer does not escalate access");
        opens.Clear();
        Reject<Win32Exception>(() => HidOutputChannel.OpenWriter(HidOutputMethod.Feature, Denied));
        Check(opens is [(0xC0000000, 0x40000000), (0x40000000, 0), (0, 0x40000000)],
            "Feature writer preserves overlapped, write-only and zero-access fallback order");

        var path = $"qa-output-{Guid.NewGuid():N}";
        var modes = new List<(HidOutputMethod, bool)>();
        var writes = new List<byte[]>();
        var replies = new Queue<byte[]>();
        var closes = 0;
        var reads = 0;
        var output = new HidOutputTransport(RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, (_, method, query) =>
        {
            modes.Add((method, query));
            return new OutputQaChannel(writes.Add, buffer =>
            {
                Check(method == HidOutputMethod.Control ? buffer is [0xF0, 0, 0, 0, 0, 0, 0, 0] : buffer.Length == 64,
                    "input buffer follows the loaded profile and is reset before each poll");
                reads++;
                var reply = replies.Dequeue();
                reply.CopyTo(buffer, 0);
                return reply.Length;
            }, () => closes++);
        });
        var request = ControlWire.CreateReadRequest(1);
        byte[] Control() => output.QueryAsync(path, request, ControlWire.Transport, default).GetAwaiter().GetResult();
        replies.Enqueue([]); // failed control transfer
        replies.Enqueue([0xF0, 0, 2, 8, 0, 0, 0, 0]);
        replies.Enqueue([0xF0, 0, 1, 49, 0, 0, 0, 0]);
        Check(ControlWire.ParseValue(Control(), 1) == 49 && reads == 3 && writes.Count == 1 && closes == 1 &&
            modes is [(HidOutputMethod.Control, true)], "control read polls one handle without repeating the request");
        for (var i = 0; i < 5; i++) replies.Enqueue([]);
        Reject<InvalidDataException>(() => Control());
        replies.Enqueue([0xFF, 0, 1, 0, 0, 0, 0, 0]);
        Reject<InvalidDataException>(() => Control());
        Check(writes.Count == 3 && reads == 9 && closes == 3, "poll cap and terminal wrong report ID");
        output.SendAsync(path, ControlWire.CreateWriteRequest(1, 77), ControlWire.Transport, default).GetAwaiter().GetResult();
        var gate = HidEndpointGate.For(path);
        var queued = request.ToArray();
        gate.Wait();
        Task send;
        try
        {
            send = output.SendOutputAsync(path, queued);
            queued[0] ^= 1;
        }
        finally { gate.Release(); }
        send.GetAwaiter().GetResult();
        Check(writes[^1].SequenceEqual(request), "queued output owns its original bytes");
        output.SendFeatureAsync(path, request).GetAwaiter().GetResult();
        Check(modes[^3] == (HidOutputMethod.Control, false) && modes[^2] == (HidOutputMethod.Stream, false) &&
            modes[^1] == (HidOutputMethod.Feature, false) && closes == 6 && reads == 9, "write-only channels never read");

        var padded = StreamWire.PadOutputReport(StreamWire.CreateSetHapticsControlRequest(true, 5), 65);
        var timeout = TimeSpan.FromSeconds(2);
        byte[] Stream() => output.QueryAsync(path, padded, StreamWire.HapticsQuery, default, timeout).GetAwaiter().GetResult();
        replies.Enqueue([0x60, 0x8A]);
        replies.Enqueue([0x61, 0x8B]);
        replies.Enqueue([0x61, 0x8A]);
        Check(Stream() is [0x61, 0x8A] && closes == 9 && writes.Count == 9 && reads == 12 &&
            modes[^1] == (HidOutputMethod.Stream, true) && writes.Skip(6).All(bytes => bytes.SequenceEqual(padded)),
            "stream retries reopen and resend only the padded request; short ACK is not zero-padded");
        for (var i = 0; i < 3; i++) replies.Enqueue([0x61]);
        Reject<InvalidDataException>(() => Stream());
        replies.Enqueue([0, 0x34, 0x12]);
        Check(output.QueryAsync(path, StreamWire.CreateFirmwareRequest(), StreamWire.Query, default, timeout)
            .GetAwaiter().GetResult() is [0, 0x34, 0x12] && closes == 13, "plain stream accepts only actual input bytes");
        Reject<ArgumentException>(() => output.SendOutputAsync(path, default).GetAwaiter().GetResult());
        Reject<ArgumentException>(() => output.QueryAsync(path, request[..7], ControlWire.Transport, default).GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => output.SendFeatureAsync(path, request, new(true)).GetAwaiter().GetResult());
        Check(modes.Count == 13, "invalid and pre-cancelled requests do not open handles");

        // The filter writer must use the same gate and must never fall through to a regular HID write.
        var pending = new TaskCompletionSource();
        HidEndpointGate.TrackPendingCall(path, pending.Task, RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(path));
        try
        {
            Reject<IOException>(() => RazerFilterControlTransport.SetFeatureAsync(path, new byte[320], default).AsTask().GetAwaiter().GetResult());
            Reject<IOException>(() => RazerFilterControlTransport.Transfer(path, request, 8, 0));
            Reject<ArgumentException>(() => RazerHidP2Transport.ReadAsync(path, [5, 1, 0, 0, 0, 0, 0], default).AsTask().GetAwaiter().GetResult());
        }
        finally { pending.SetResult(); }
        Reject<OperationCanceledException>(() => RazerFilterControlTransport.SetFeatureAsync(path, new byte[320], new(true)).AsTask().GetAwaiter().GetResult());
        Check(!HidEndpointGate.IsNativeCallPending(path) && HidEndpointGate.For(path).CurrentCount == 1, "control gate released");
    }
}
#endif
