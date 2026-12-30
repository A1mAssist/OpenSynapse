namespace OpenSynapse.Core.DevicePacks;

internal readonly record struct HidReply(byte[]? Data, bool Resend = false)
{
    internal static HidReply ReadAgain => default;
    internal static HidReply SendAgain => new(null, true);
}

// One transaction per invocation. Only host code can allow a second send or poll a pending command.
internal sealed class HidReportEngine(int sends, int reads)
{
    internal int Attempt { get; private set; }
    internal int Read { get; private set; }
    internal int ReadLimit { get; set; } = reads;

    internal async ValueTask<byte[]?> ExchangeAsync(Func<ValueTask<bool>>? send, Func<ValueTask<HidReply>> receive,
        CancellationToken token, Func<ValueTask>? onReadLimit = null)
    {
        for (Attempt = 1; Attempt <= sends; Attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (send is not null && !await send().ConfigureAwait(false)) continue;
            var resend = false;
            for (Read = 1; Read <= ReadLimit; Read++)
            {
                token.ThrowIfCancellationRequested();
                var reply = await receive().ConfigureAwait(false);
                if (reply.Data is not null) return reply.Data;
                if (reply.Resend)
                {
                    resend = true;
                    break;
                }
            }
            if (!resend && onReadLimit is not null) await onReadLimit().ConfigureAwait(false);
        }
        return null;
    }

    internal static HidReportState Run(HidReportSequence.Step[] steps, Func<byte[], HidReportExchange, byte[]> exchange,
        ushort input, Func<string, string>? responseError, (int Offset, byte Value)? address)
    {
        var state = new HidReportState();
        var transaction = new HidReportEngine(1, 1);
        foreach (var step in steps)
        {
            var report = step.Report;
            var frame = report.Request.Encode(state.Reply, input);
            if (address is { } slot) frame[slot.Offset] = slot.Value;
            // The atomic callback may reuse the request buffer. Keep an original only for echo validation.
            ValueTask<HidReply> Receive()
            {
                var reply = exchange(report.EchoesRequest ? [.. frame] : frame, report);
                try
                {
                    reply = report.Check(reply, frame);
                    foreach (var (index, min, max) in step.Guards)
                        if (reply[index] < min || reply[index] > max) throw new InvalidDataException($"response.guard[{index}]");
                    step.Decode?.Invoke(state, reply);
                    return new(new HidReply(reply));
                }
                catch (InvalidDataException error) when (responseError is not null)
                {
                    throw new InvalidDataException(responseError(error.Message), error);
                }
            }
            // Receive is synchronous and has no asynchronous transport or retry hook.
            state.Reply = transaction.ExchangeAsync(null, Receive, default).GetAwaiter().GetResult()!;
        }
        return state;
    }
}
