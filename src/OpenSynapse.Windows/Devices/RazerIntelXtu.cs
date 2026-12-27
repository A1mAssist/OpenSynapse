using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.Windows.Devices;

internal static partial class RazerIntelXtu
{
    // CpuPowerLimitApplication serializes these probes with writes and rollbacks.
    private static readonly ReadBackoff Backoff = new();

    internal sealed class ReadBackoff
    {
        private readonly Dictionary<ushort, (long RetryAt, int Seconds, string Reason)> _timeouts = new();

        internal string? Reason(ushort pid, long now) =>
            _timeouts.TryGetValue(pid, out var last) && now < last.RetryAt ? last.Reason : null;

        internal int TimedOut(ushort pid, long now, string reason)
        {
            var seconds = _timeouts.TryGetValue(pid, out var last) ? Math.Min(300, last.Seconds * 2) : 60;
            _timeouts[pid] = (now + seconds * 1000, seconds, reason);
            return seconds;
        }

        internal bool Recovered(ushort pid) => _timeouts.Remove(pid);
    }

    internal static async Task<CpuPowerLimitReport> ReadAsync(ushort productId, CancellationToken token)
    {
        var platform = IntelXtuPlatform.For(productId);
        if (platform is null || !IsIntel) return await CpuPowerLimitBroker.ReadAsync(token).ConfigureAwait(false);

        var install = false;
        var reason = Backoff.Reason(productId, Environment.TickCount64);
        var skipped = reason is not null;
        var retrySeconds = 0;
        try
        {
            install = await Task.Run(() => Components(platform), token).ConfigureAwait(false) != (true, true);
            if (install)
            {
                Backoff.Recovered(productId);
                reason = null;
            }
            else if (!skipped)
            {
                var report = await RunAsync(new IntelXtuRequest { ProductId = productId }, token).ConfigureAwait(false);
                if (Backoff.Recovered(productId))
                    LocalDiagnosticLog.Default.TryWrite("cpu-power", $"pid={productId:X4} Intel XTU read recovered.");
                return report;
            }
        }
        catch (TimeoutException error)
        {
            reason = $"Intel XTU: {error.Message}";
            retrySeconds = Backoff.TimedOut(productId, Environment.TickCount64, reason);
        }
        catch (Exception error) when (IsComponentFailure(error))
        {
            reason = $"Intel XTU: {error.Message}";
        }

        // Only a probe may fall back. A failed/uncertain SDK write is never retried over MSR.
        var fallback = await CpuPowerLimitBroker.ReadAsync(token).ConfigureAwait(false);
        if (!skipped && reason is not null)
            LocalDiagnosticLog.Default.TryWrite("cpu-power",
                $"pid={productId:X4} sdk={platform.SdkVersion} {reason} retrySeconds={retrySeconds} fallback={fallback.Backend}/{fallback.Availability}");
        return fallback with
        {
            BladeProductId = productId,
            CanInstallXtu = install,
            Detail = reason == null ? fallback.Detail : string.Join(" · ", new[] { reason, fallback.Detail }
                .Where(s => !string.IsNullOrWhiteSpace(s))),
        };
    }

    internal static async Task<CpuPowerLimitReport> ApplyAsync(ushort productId, CpuPowerLimitBaseline target,
        bool restore, CancellationToken token)
    {
        try
        {
            return await RunAsync(new IntelXtuRequest
            {
                ProductId = productId, Pl1 = (decimal)target.Pl1Watts, Pl2 = (decimal)target.Pl2Watts,
                Restore = restore, Settings = target.Xtu ?? default,
            }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsComponentFailure(error))
        {
            throw new InvalidOperationException($"Intel XTU: {error.Message}", error);
        }
    }

    private static async Task<CpuPowerLimitReport> RunAsync(IntelXtuRequest request, CancellationToken token)
    {
        using var process = await Task.Run(() => StartHost(request, token), token).ConfigureAwait(false);
        var output = process.StandardOutput.ReadToEndAsync();
        string stage = "stage=host-start";
        string? error = null;
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not { Length: > 0 } message) return;
            if (message.StartsWith("stage=", StringComparison.Ordinal)) Volatile.Write(ref stage, message);
            else error = message;
        };
        process.BeginErrorReadLine();
        // After dispatch, let a write verify or roll back even if the page was closed.
        var writing = request.Pl1.HasValue;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(writing ? CancellationToken.None : token);
        var seconds = writing ? 25 : 3;
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (writing || !token.IsCancellationRequested)
        {
            var detail = $"{Volatile.Read(ref stage)} timeout={seconds}s";
            if (writing) throw new IOException($"XTU write timed out; hardware state unknown. {detail}");
            throw new TimeoutException($"XTU read timed out. {detail}");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Exited between the status check and Kill.
        }
        if (process.ExitCode != 0)
        {
            throw new IOException(error ?? $"XTU host exited ({process.ExitCode}). {stage}");
        }
        var state = JsonSerializer.Deserialize<IntelXtuState>(await output.ConfigureAwait(false))
            ?? throw new InvalidDataException("Empty XTU response.");
        if (state.Pl1 is < 8 or > 250 || state.Pl2 is < 8 or > 250)
            throw new InvalidDataException("Invalid XTU response.");
        return new CpuPowerLimitReport(CpuPowerLimitAvailability.Available, null,
            (double)state.Pl1, (double)state.Pl2, (double)state.Pl1, (double)state.Pl2,
            (double)state.MaxPl2, state.Locked, VoltageOffsetMillivolts: state.Current.OffsetMillivolts,
            SupportsSeparateLimits: true, MinimumWatts: (double)state.MinPl1, StepWatts: 1,
            Backend: CpuPowerLimitBackend.RazerIntelXtu, BladeProductId: request.ProductId, Xtu: state);
    }
}
