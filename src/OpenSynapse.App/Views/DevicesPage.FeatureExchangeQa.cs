#if DEBUG
using System.ComponentModel;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private sealed class ExchangeQaChannel(Func<byte[], byte[]> read, Action<byte[]>? send = null, Action? close = null)
        : IHidFeatureChannel
    {
        private byte[]? _request;
        public void Send(byte[] report)
        {
            Check(_request is null, "each repeated write must use a fresh handle");
            _request = report;
            send?.Invoke(report);
        }
        public byte[] Read() => read(_request ?? throw new InvalidOperationException("No request sent."));
        public void Dispose() => close?.Invoke();
    }

    private static Func<int, byte, IHidFeatureChannel> ReplayFeature(Func<byte[], byte[]> reply) =>
        (_, _) => new ExchangeQaChannel(reply);

    private static void VerifyFeatureExchange()
    {
        static T Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T error) { return error; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        var path = $"qa-feature-exchange-{Guid.NewGuid():N}";
        var writes = new List<byte[]>();
        var reads = 0;
        var closed = 0;
        var replies = new Queue<Func<byte[], byte[]>>();
        void Expect(int sends, int polls, string reason)
        {
            Check(writes.Count == sends && closed == sends && reads == polls && replies.Count == 0, reason);
            writes.Clear();
            closed = reads = 0;
        }
        IHidFeatureChannel Open(int length, byte id) => new ExchangeQaChannel(request =>
        {
            reads++;
            return replies.Dequeue()(request);
        }, request =>
        {
            Check(length == request.Length && id == request[0] && writes.Count == closed, "fresh handle and matching report id");
            writes.Add(request);
        }, () => closed++);
        HidFeatureExchange Bind(HidFeaturePlan plan) => new(path, plan,
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, Open);
        void Reply(byte status, int? change = null) => replies.Enqueue(request =>
        {
            var report = request.ToArray();
            report[1] = status;
            if (change is int offset) report[offset]++;
            return report;
        });
        var audio = Bind(RazerProtocol25FeatureProtocol.Exchange);
        var request = RazerProtocol25FeatureProtocol.CreateRequest(0x0570, RazerCarolAudioProtocol.GetAutoSleep(7));
        byte[] Query() => audio.QueryAsync(request, default).GetAwaiter().GetResult();
        replies.Enqueue(_ => throw new Win32Exception(31));
        Reply(5, 2); // Stale unsupported response: correlation comes first.
        Reply(2, 6);
        Reply(1);
        Reply(3);
        Reply(2);
        Check(Query()[1] == 2 && writes.All(x => x.SequenceEqual(request)), "resends keep the original transaction");
        Expect(2, 6, "audio polls read failures, stale replies, wrong size and busy before an explicit resend");
        for (var i = 0; i < 10; i++) Reply(4);
        Reply(2);
        Query();
        Expect(2, 11, "the read cap forces a fresh handle and a single repeat");
        Reply(5);
        Reject<NotSupportedException>(() => Query());
        Reply(0xFA);
        Check(Reject<InvalidOperationException>(() => Query()).Message.Contains("0xFA"), "unknown status code");
        Expect(2, 2, "unsupported and unknown statuses fail without retries");
        for (var i = 0; i < 20; i++) Reply(0);
        var timeout = Reject<TimeoutException>(() => Query());
        Check(timeout.Message.Contains($"Request header={Convert.ToHexString(request.AsSpan(0, 9))}"), "timeout header");
        Expect(20, 20, "bounded resends");

        var accessory = Bind(RazerAccessoryProtocol.Exchange);
        Reply(4);
        Reply(2, 6);
        Check(accessory.QueryAsync(request, default).GetAwaiter().GetResult()[6] != request[6],
            "the same envelope permits variable payloads only on the selected route");
        Expect(1, 2, "variable accessory payload after busy");
        Reply(3);
        Reject<InvalidOperationException>(() => accessory.QueryAsync(request, default).GetAwaiter().GetResult());
        accessory.SendAsync(new byte[91], default).GetAwaiter().GetResult();
        Expect(2, 1, "no accessory resend on status 3; write-only frames do not poll");

        var direct = Bind(RazerRipsawProtocol.Exchange);
        var volume = RazerRipsawProtocol.CreateReadVolume();
        replies.Enqueue(_ => throw new Win32Exception(31));
        Reject<Win32Exception>(() => direct.QueryAsync(volume, default).GetAwaiter().GetResult());
        Reply(0xFF);
        Check(direct.QueryAsync(volume, default).GetAwaiter().GetResult()[1] == 0xFF, "unframed replies have no status byte");
        Expect(2, 2, "one unframed read without retries on native error");
        Reject<InvalidOperationException>(() => direct.SendAsync(volume, default).GetAwaiter().GetResult());
        Reject<InvalidOperationException>(() => audio.SendAsync(request, default).GetAwaiter().GetResult());
        volume[0]++;
        Reject<InvalidDataException>(() => direct.QueryAsync(volume, default).GetAwaiter().GetResult());
        Reject<ArgumentException>(() => audio.QueryAsync(new byte[91], default).GetAwaiter().GetResult());
        Reject<ArgumentException>(() => accessory.SendAsync(new byte[66], default).GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => audio.QueryAsync(request, new(true)).GetAwaiter().GetResult());
        Expect(0, 0, "invalid or cancelled requests never open handles");
    }
}
#endif
