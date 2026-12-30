using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// The host supplies the maintenance lease and chooses an admitted plan. Polls stay on the same native
// thread and handle. A whole-request retry opens a fresh handle with its own timeout, under the same gate.
internal sealed class HidOutputTransport(Func<string, IDisposable> enterOperation,
    Func<string, HidOutputMethod, bool, IHidOutputChannel>? open = null)
{
    private static readonly PackJson Writes = TrustedHidData.Load("output-channels").Object("stream", "feature");
    private static readonly HidOutputPlan Stream = new(Writes["stream"]), Feature = new(Writes["feature"]);

    internal Task SendFeatureAsync(string path, ReadOnlyMemory<byte> report, CancellationToken cancellationToken = default) =>
        SendAsync(path, report, Feature, cancellationToken);

    internal Task SendOutputAsync(string path, ReadOnlyMemory<byte> report, CancellationToken cancellationToken = default) =>
        SendAsync(path, report, Stream, cancellationToken);

    internal Task SendAsync(string path, ReadOnlyMemory<byte> report, HidOutputPlan plan, CancellationToken cancellationToken) =>
        ExchangeAsync(path, report, plan, query: false, null, cancellationToken);

    internal Task<byte[]> QueryAsync(string path, ReadOnlyMemory<byte> report, HidOutputPlan plan,
        CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        ExchangeAsync(path, report, plan, query: true, timeout, cancellationToken);

    private async Task<byte[]> ExchangeAsync(string path, ReadOnlyMemory<byte> report, HidOutputPlan plan,
        bool query, TimeSpan? timeout, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        plan.Validate(report.Length, query);
        var deadline = plan.Timeout ?? timeout ?? throw new ArgumentException("The channel requires an endpoint timeout.");
        var gate = HidEndpointGate.For(path);
        var lease = enterOperation(path);
        Task? pending = null;
        try
        {
            if (!await gate.WaitAsync(plan.GateTimeout, token).ConfigureAwait(false))
                throw new TimeoutException("The HID endpoint is still busy.");
            try
            {
                HidEndpointGate.ThrowIfNativeCallPending(path);
                var frame = plan.Frame(report);
                async ValueTask<HidReply> Attempt()
                {
                    var result = await CancellableNativeCall.RunAsync(
                        worker => Transfer(path, frame, plan, query, worker), deadline, token, task => pending = task)
                        .ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return result is null ? HidReply.SendAgain : new(result);
                }
                var response = await new HidReportEngine(query ? plan.Sends : 1, 1)
                    .ExchangeAsync(null, Attempt, token).ConfigureAwait(false);
                return response ?? throw new InvalidDataException("No matching HID input report.");
            }
            finally
            {
                if (pending is not null) HidEndpointGate.TrackPendingCall(path, pending, lease);
                gate.Release();
            }
        }
        finally
        {
            if (pending is null) lease.Dispose();
        }
    }

    private byte[]? Transfer(string path, byte[] frame, HidOutputPlan plan, bool query, CancellationToken token)
    {
        using var channel = open is null ? new HidOutputChannel(path, plan, query) : open(path, plan.Method, query);
        token.ThrowIfCancellationRequested();
        channel.Write(frame);
        if (!query) return [];

        HidReply Poll()
        {
            if (plan.Delay > TimeSpan.Zero) Thread.Sleep(plan.Delay);
            token.ThrowIfCancellationRequested();
            var buffer = new byte[plan.BufferLength];
            if (plan.Method == HidOutputMethod.Control) buffer[0] = plan.InputId(frame[0]);
            var read = channel.Read(buffer);
            token.ThrowIfCancellationRequested();
            var payload = plan.NormalizeInput(buffer, read);
            return plan.Matches(payload, frame) ? new(payload) : HidReply.ReadAgain;
        }
        if (plan.UntilMatch) return HidReportEngine.ReceiveUntilCancelled(Poll, token);
        return new HidReportEngine(1, plan.Reads).Exchange(null, Poll, token);
    }
}
