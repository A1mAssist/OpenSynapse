using System.ComponentModel;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// One synchronous exchange under the endpoint gate, from opening the handle through the final poll.
// A retry opens a fresh handle; neither a mismatched reply nor a busy poll alone repeats the write.
internal sealed class HidFeatureExchange(string path, HidFeaturePlan plan, Func<string, IDisposable> enterOperation,
    Func<int, byte, IHidFeatureChannel>? open = null)
{
    internal Task<byte[]> QueryAsync(byte[] request, CancellationToken token) =>
        ExchangeAsync(request, query: true, token);

    internal Task SendAsync(byte[] request, CancellationToken token) =>
        ExchangeAsync(request, query: false, token);

    private async Task<byte[]> ExchangeAsync(byte[] request, bool query, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        request = request.ToArray();
        plan.Validate(request, query);
        var gate = HidEndpointGate.For(path);
        var timeout = plan.Polling.Timeout;
        if (!await gate.WaitAsync(timeout, token).ConfigureAwait(false))
            throw new TimeoutException(plan.Errors.Occupied);
        try
        {
            HidEndpointGate.ThrowIfNativeCallPending(path);
            var lease = enterOperation(path);
            Task? pending = null;
            try
            {
                return await CancellableNativeCall.RunAsync(worker => Exchange(request, query, worker),
                    timeout, token, task => pending = task).ConfigureAwait(false);
            }
            finally
            {
                if (pending is null) lease.Dispose();
                else HidEndpointGate.TrackPendingCall(path, pending, lease);
            }
        }
        finally { gate.Release(); }
    }

    private byte[] Exchange(byte[] request, bool query, CancellationToken token)
    {
        IHidFeatureChannel? channel = null;
        byte[]? last = null;
        string? failure = null;
        var polling = plan.Polling;
        void Send()
        {
            channel?.Dispose();
            channel = null;
            channel = open is null
                ? new HidFeatureChannel(path, request.Length, request[0], plan.Errors.Open, plan.Errors.Write, plan.Errors.Read)
                : open(request.Length, request[0]);
            token.ThrowIfCancellationRequested();
            channel.Send(request);
        }
        HidReply Receive()
        {
            if (!query) return new([]);
            if (polling.Delay > TimeSpan.Zero) Thread.Sleep(polling.Delay);
            token.ThrowIfCancellationRequested();
            try { last = channel!.Read(); }
            catch (Win32Exception error) when (plan.RetryReadErrors)
            {
                failure = error.Message;
                return HidReply.ReadAgain;
            }
            return plan.Evaluate(request, last);
        }
        try
        {
            return new HidReportEngine(query ? polling.Sends : 1, query ? polling.Reads : 1)
                .Exchange(Send, Receive, token) ?? throw plan.Timeout(request, last, failure);
        }
        finally { channel?.Dispose(); }
    }
}
