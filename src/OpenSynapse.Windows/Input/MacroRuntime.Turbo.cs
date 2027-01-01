using System.Runtime.InteropServices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal sealed partial class MacroRuntime
{
    private const int TurboHoldMilliseconds = 15;
    private const int TurboTimerResolutionMilliseconds = 1;
    private readonly object _turboGate = new();
    private readonly Dictionary<string, CancellationTokenSource> _turboRepeats =
        new(StringComparer.Ordinal);
    private readonly Dictionary<CancellationTokenSource, TaskCompletionSource> _turboCompletions = [];
    private Task TurboCompletion
    {
        get { lock (_turboGate) return Task.WhenAll(_turboCompletions.Values.Select(value => value.Task)); }
    }

    internal Func<MacroInput, bool, RazerTurboBinding?>? TurboResolver { get; set; }

    private void StartTurbo(MacroInput trigger, RazerTurboBinding binding, long? inputGeneration = null)
    {
        if (Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return;
        }
        var key = TurboKey(trigger);
        var drain = OutputCompletion;
        CancellationTokenSource? previous;
        CancellationTokenSource? fresh = null;
        lock (_turboGate)
        {
            if (_disposed || Volatile.Read(ref _deviceIoPaused) != 0 ||
                inputGeneration is { } expected && expected != Volatile.Read(ref _inputGeneration))
            {
                return;
            }
            if (_turboRepeats.TryGetValue(key, out previous))
            {
                _turboRepeats.Remove(key);
            }
            else
            {
                previous = null;
                fresh = new CancellationTokenSource();
                _turboRepeats[key] = fresh;
                _turboCompletions[fresh] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        if (previous is not null)
        {
            // A private key that reports only presses, or whose release was lost
            // with the device, would otherwise repeat until the app restarts.
            // The next press is the stop control.
            try { previous.Cancel(); } catch (ObjectDisposedException) { }
            _log?.Invoke($"turbo stopped by a second press: {key}");
            return;
        }

        binding = binding with
        {
            IntervalMilliseconds = Math.Max(
                binding.IntervalMilliseconds,
                RazerTurboBindingResolver.MinimumIntervalMilliseconds),
        };
        _log?.Invoke(
            $"turbo started: {key} button={binding.MouseButton} interval={binding.IntervalMilliseconds}ms");
        _ = Task.Run(() => RunTurboAsync(key, binding, fresh!, drain));
    }

    private void StopTurbo(MacroInput trigger) => StopTurbo(TurboKey(trigger));

    private void StopTurbo(string key)
    {
        CancellationTokenSource? cancellation;
        lock (_turboGate)
        {
            if (!_turboRepeats.Remove(key, out cancellation))
            {
                return;
            }
        }

        _log?.Invoke($"turbo stopped: {key}");
        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal void StopAllTurbo()
    {
        CancellationTokenSource[] active;
        lock (_turboGate)
        {
            active = _turboRepeats.Values.ToArray();
            _turboRepeats.Clear();
        }

        foreach (var cancellation in active)
        {
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task RunTurboAsync(
        string key,
        RazerTurboBinding binding,
        CancellationTokenSource cancellation, Task drain)
    {
        var target = new MacroInput
        {
            Kind = MacroInputKind.MouseButton,
            MouseButton = binding.MouseButton,
        };
        var hold = Math.Min(
            TurboHoldMilliseconds,
            Math.Max(1, binding.IntervalMilliseconds - 1));
        var timerRaised =
            TimeBeginPeriod(TurboTimerResolutionMilliseconds) == 0;
        var token = cancellation.Token;
        var held = false;
        try
        {
            await drain.ConfigureAwait(false);
            var interval = TimeSpan.FromMilliseconds(
                Math.Max(1, binding.IntervalMilliseconds));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var next = TimeSpan.Zero;
            while (!token.IsCancellationRequested &&
                Volatile.Read(ref _deviceIoPaused) == 0)
            {
                await SendOwnedInputAsync(target, isDown: true, cancellation, token).ConfigureAwait(false);
                held = true;
                await Task.Delay(hold, token).ConfigureAwait(false);
                await SendOwnedInputAsync(target, isDown: false, cancellation, token).ConfigureAwait(false);
                held = false;

                // Sleep to an absolute deadline: the two SendInput calls and the hold
                // delay cost several milliseconds each, and sleeping a fixed remainder
                // made a 50 ms turbo run at ~62 ms whenever a macro shared the runtime.
                next += interval;
                var remaining = next - clock.Elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, token).ConfigureAwait(false);
                }
                else if (remaining < -interval)
                {
                    // More than a whole period behind (suspended or starved):
                    // resync instead of firing a catch-up burst.
                    next = clock.Elapsed;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _log?.Invoke($"turbo repeat failed: {exception.Message}");
        }
        finally
        {
            if (timerRaised)
            {
                TimeEndPeriod(TurboTimerResolutionMilliseconds);
            }

            if (held)
            {
                try
                {
                    await SendOwnedInputAsync(target, isDown: false, cancellation, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    _log?.Invoke($"turbo release failed: {exception.Message}");
                    await _output.FlushPendingOutputReleasesAsync().ConfigureAwait(false);
                }
            }

            lock (_turboGate)
            {
                if (_turboRepeats.TryGetValue(key, out var current) &&
                    ReferenceEquals(current, cancellation))
                {
                    _turboRepeats.Remove(key);
                }
                _turboCompletions.Remove(cancellation, out var completed);
                completed?.TrySetResult();
            }

            cancellation.Dispose();
        }
    }

    private static string TurboKey(MacroInput input) =>
        $"{input.DeviceId:X4}:{input.RazerKeyCode:X2}:{input.InstanceId?.Trim().ToUpperInvariant()}";

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint period);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint period);
}
