using System.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeypadMappingRuntime
{
    private async Task StartTurboAsync(byte buttonId, Press press, RazerHidButtonAssignment assignment,
        CancellationToken cancellationToken)
    {
        var data = assignment.Data;
        var interval = (data[^2] << 8) | data[^1];
        var outputs = CreateOutputs(assignment).ToArray();
        var clock = Stopwatch.StartNew();
        await PulseTurboAsync(press, outputs, interval, cancellationToken).ConfigureAwait(false);
        // Wheel notifications are pulses without a release; never turn one into an endless repeat.
        if (_options.IsWheel(buttonId)) return;
        var stop = new CancellationTokenSource();
        press.TurboCancellation = stop;
        _ = RepeatTurboAsync(buttonId, press, outputs, interval, clock, stop);
    }

    private async Task PulseTurboAsync(Press press, IReadOnlyList<MacroInput> outputs, int interval,
        CancellationToken cancellationToken)
    {
        foreach (var output in outputs)
        {
            if (output.Kind == MacroInputKind.MouseWheel)
                await SendAsync(output, false, cancellationToken).ConfigureAwait(false);
            else
                await HoldAsync(press, output, cancellationToken).ConfigureAwait(false);
        }
        if (press.Outputs.Count > 0)
            await Task.Delay(Math.Min(15, Math.Max(1, interval / 2)), cancellationToken).ConfigureAwait(false);
        await ReleaseOutputsAsync(press).ConfigureAwait(false);
    }

    private async Task RepeatTurboAsync(byte buttonId, Press press, IReadOnlyList<MacroInput> outputs,
        int intervalMilliseconds, Stopwatch clock, CancellationTokenSource stop)
    {
        var token = stop.Token;
        var interval = TimeSpan.FromMilliseconds(intervalMilliseconds);
        var next = interval;
        try
        {
            while (true)
            {
                var remaining = next - clock.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token).ConfigureAwait(false);
                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_disposed || !_pressed.TryGetValue(buttonId, out var current) || !ReferenceEquals(current, press)) return;
                    token.ThrowIfCancellationRequested();
                    await PulseTurboAsync(press, outputs, intervalMilliseconds, token).ConfigureAwait(false);
                }
                finally { _gate.Release(); }
                next += interval;
                if (clock.Elapsed - next > interval) next = clock.Elapsed + interval;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _disposed = true;
                try { await ReleaseAllCoreAsync().ConfigureAwait(false); }
                catch (Exception cleanup) { exception = new AggregateException(exception, cleanup); }
                _completion.TrySetException(exception);
            }
            finally { _gate.Release(); }
        }
        finally { stop.Dispose(); }
    }

    private static void StopTurbo(Press press)
    {
        var stop = press.TurboCancellation;
        press.TurboCancellation = null;
        stop?.Cancel();
    }
}
