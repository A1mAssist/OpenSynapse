#if DEBUG
using System.Threading;
using System.Threading.Tasks;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Pod = OpenSynapse.Windows.Protocols.RazerLaylaProtocol;
using PodEvent = OpenSynapse.Windows.Protocols.RazerLaylaInput;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyLaylaWireData()
    {
        Check(Pod.ServiceUuid == new Guid("0000fd65-0000-1000-8000-00805f9b34fb") &&
            Pod.WriteUuid == new Guid("416d0000-2d52-617a-6572-424c4501f40a") &&
            Pod.NotifyUuid == new Guid("416d0001-2d52-617a-6572-424c4501f40a"), "Layla GATT channels");
        var container = Guid.NewGuid();
        var hid = new WindowsHidDiscovery.HidInterfaceDescriptor("qa", "pod", 0x1532, 0x0566, 4, 0, 0, 0, 0,
            default, "Pod", container.ToString());
        Check(RazerLaylaHidInput.MatchesIdentity(hid, container) &&
            !RazerLaylaHidInput.MatchesIdentity(hid with { ProductId = 0x0567 }, container) &&
            !RazerLaylaHidInput.MatchesIdentity(hid with { InputReportByteLength = 3 }, container) &&
            !RazerLaylaHidInput.MatchesIdentity(hid, Guid.NewGuid()), "Layla HID collection identity");
        string[] events = ["010001FF", "01000200", "01000300", "01000400", "01010101", "01020000", "01000001", "010000FF"];
        foreach (var input in Enum.GetValues<PodEvent>())
            Check(Pod.ParseInput(Convert.FromHexString(events[(int)input])) == input, $"Layla input: {input}");
        Check(Pod.ParseInput([1, 9, 1, 1]) is null && Pod.ParseInput([1, 0, 5, 1]) is null &&
            Pod.ParseInput([1, 1, 1]) is null && Pod.ParseInput([2, 1, 1, 1]) is null, "Layla unknown input priority");
        foreach (var invalid in new[] { new byte[7], new byte[20], Convert.FromHexString("0200000105810002") })
        {
            try { Pod.ParseResponse(invalid); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Layla accepted an invalid payload length.");
        }

        var transport = new LaylaReplay();
        var pod = new RazerLaylaService(transport, transport, (_, _) => Task.CompletedTask);
        try
        {
            pod.StartAsync(default).GetAwaiter().GetResult();
            var state = pod.ReadStateAsync().GetAwaiter().GetResult();
            Check(state is { Firmware: "1.2.3", Serial: "AB", BatteryPercent: 50, Errors.Count: 0 }, "Layla identity and battery");
            pod.SetOledBrightnessAsync(66).GetAwaiter().GetResult();
            pod.SetOledScreensaverAsync(1, 2).GetAwaiter().GetResult();
        }
        finally { pod.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        Check(transport.Complete && pod.Error is null, "Layla restored mode before closing input");
    }

    private sealed class LaylaReplay : IRazerBleTransport, IRazerLaylaInputSource
    {
        private readonly Queue<(string Request, string Reply)> _frames = new(new (string, string)[]
        {
            ("00000002010200000500", "0000000001020002"),
            ("0100000000810000", "010000040081000201020300"),
            ("0200000001830000", "0203000001830002410042"), // firmware's little-endian length variant
            ("0300000005810000", "030000010581000280"),
            ("040000011703000042", "0400000017030002"),
            ("0500000017830000", "050000011783000242"),
            ("06000002170F00000102", "06000000170F0002"),
            ("07000000178F0000", "07000002178F00020102"),
            ("08000002010200000501", "0800000001020002"),
        });

        internal bool Complete => _frames.Count == 0;
        public Task RunAsync(Func<PodEvent, CancellationToken, Task> dispatch, CancellationToken token) =>
            Task.Delay(Timeout.Infinite, token);

        public Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> frame, TimeSpan timeout, CancellationToken token)
        {
            var (request, reply) = _frames.Dequeue();
            Check(timeout.TotalMilliseconds == 1500 && Convert.ToHexString(frame.Span) == request, $"Layla request {request}");
            return Task.FromResult<byte[]?>(Convert.FromHexString(reply));
        }

        public void Dispose() => Check(Complete, "Layla closed a live transport");
    }
}
#endif
