#if DEBUG
using System.ComponentModel;
using OpenSynapse.Windows.Protocols;
using Avnera = OpenSynapse.Windows.Protocols.RazerAvnera65Protocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private sealed class HeaderQaChannel : IHidFeatureChannel
    {
        internal int Feature, Output, Reads, Inputs;
        internal Action<byte[]>? OnOutput;
        internal Func<int, byte[]>? Receive;
        internal Func<int, byte, int, byte[]>? Input;
        public byte[] ReadInput(int length, byte reportId) => Input?.Invoke(length, reportId, ++Inputs)
            ?? throw new InvalidOperationException("Unexpected status request");
        public void Send(byte[] report) => Feature++;
        public void WriteOutput(byte[] report) { Output++; OnOutput?.Invoke(report); }
        public byte[] Read() => Receive?.Invoke(++Reads) ?? throw new InvalidOperationException("Unexpected poll");
        public void Dispose() { }
    }

    private static void VerifyHeaderFeatureRoute()
    {
        static void Reject<T>(Task operation) where T : Exception
        {
            try { operation.GetAwaiter().GetResult(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}");
        }
        var route = RazerAvnera65Wire.Route(0x051A, 64);
        var standard = RazerAvnera65Wire.Route(0x051A, 65);
        var other = RazerAvnera65Wire.Route(0x0528, 64);
        Check(route.Polling is { Sends: 5, Reads: 5 } && route.Polling.Delay.TotalMilliseconds == 20 &&
            route.Polling.Timeout.TotalSeconds == 1 && route.Deadline == HidDeadline.Exchange,
            "request retries and reads share one deadline");
        foreach (var command in new[] { Avnera.CreateChromaBrightnessRequest(), Avnera.CreateChromaEffectRequest(),
            Avnera.CreateSetChromaEffectRequest(RazerChromaEffect.Static, 1, 2, 3), Avnera.CreateSetChromaBrightnessRequest(50),
            Avnera.CreateSetChromaFrameRequest(1, 2, 3) })
            Check(!route.UseStream(command) && standard.UseStream(command) && other.UseStream(command), "Avnera Feature exception");

        var request = Avnera.CreateBatteryRequest();
        var matched = Convert.FromHexString("FF0F00FE12041F0805000008000057");
        var io = new HeaderQaChannel { Receive = count => count == 6 ? matched : new byte[64] };
        var channel = new HidFeatureSession(route, io);
        try
        {
            var reply = channel.QueryAsync(request, Avnera.BatteryHeader, default).GetAwaiter().GetResult();
            Check(reply == matched && io is { Reads: 6, Feature: 0, Output: 2 }, "repeat a query only after all five polls miss");
            channel.SendAsync(Avnera.CreateSetChromaFrameRequest(1, 2, 3), default).GetAwaiter().GetResult();
            Check(io is { Reads: 6, Feature: 1, Output: 2 }, "unacknowledged writes issue exactly one Feature");
            io.OnOutput = _ => throw new Win32Exception(5);
            Reject<Win32Exception>(channel.SendAsync(request, default));
            Check(io is { Feature: 1, Output: 3 }, "access denied cannot switch transports");
            io.OnOutput = _ => throw new Win32Exception(87);
            channel.SendAsync(request, default).GetAwaiter().GetResult();
            channel.SendAsync(request, default).GetAwaiter().GetResult();
            Check(io is { Reads: 6, Feature: 3, Output: 4 }, "only invalid-parameter selects Feature for the remaining handle lifetime");
        }
        finally { channel.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        using var cancel = new CancellationTokenSource();
        io = new() { OnOutput = _ => { cancel.Cancel(); throw new Win32Exception(87); } };
        channel = new(standard, io);
        try
        {
            Reject<OperationCanceledException>(channel.SendAsync(request, cancel.Token));
            Reject<IOException>(channel.SendAsync(request, default));
            Check(io is { Output: 1, Feature: 0 }, "no late fallback or reuse after a cancelled native call");
        }
        finally { channel.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
#endif
