using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static partial class RazerIntelXtu
{
    // CpuPowerLimitApplication serializes these probes with writes and rollbacks.
    private static readonly ReadBackoff Backoff = new();
    private static readonly HashSet<ushort> ServiceReaders = [];

    internal sealed class AccessRepeatedlyDeniedException(string detail)
        : TimeoutException($"XTU service repeatedly denied access. {detail}");

    internal sealed class ReadBackoff
    {
        private readonly Dictionary<ushort, (long RetryAt, int Seconds, string Reason, bool NeedsService)> _timeouts = new();

        internal string? Reason(ushort pid, long now) =>
            _timeouts.TryGetValue(pid, out var last) && now < last.RetryAt ? last.Reason : null;

        internal bool NeedsService(ushort pid) => _timeouts.GetValueOrDefault(pid).NeedsService;

        internal int TimedOut(ushort pid, long now, string reason, bool needsService = false)
        {
            var seconds = _timeouts.TryGetValue(pid, out var last) ? Math.Min(300, last.Seconds * 2) : 60;
            _timeouts[pid] = (now + seconds * 1000, seconds, reason, needsService);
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
                ServiceReaders.Remove(productId);
                Backoff.Recovered(productId);
                reason = null;
            }
            else if (!skipped)
            {
                var report = await ProbeAsync(productId, token, ServiceReaders.Contains(productId),
                    RunAsync, OpenSynapseServiceClient.SendIntelXtuAsync).ConfigureAwait(false);
                if (report.XtuViaService && ServiceReaders.Add(productId))
                    LocalDiagnosticLog.Default.TryWrite("cpu-power", $"pid={productId:X4} XTU WCF access denied; using OpenSynapseService.");
                if (Backoff.Recovered(productId))
                    LocalDiagnosticLog.Default.TryWrite("cpu-power", $"pid={productId:X4} Intel XTU read recovered.");
                return report;
            }
        }
        catch (Exception error) when (error is TimeoutException or OpenSynapseServiceClient.XtuServiceException)
        {
            ServiceReaders.Remove(productId);
            reason = $"Intel XTU: {error.Message}";
            retrySeconds = Backoff.TimedOut(productId, Environment.TickCount64, reason,
                error is OpenSynapseServiceClient.XtuServiceException { NeedsService: true });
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
            XtuMachineServiceRequired = (skipped || retrySeconds > 0) && Backoff.NeedsService(productId),
            Detail = reason == null ? fallback.Detail : string.Join(" · ", new[] { reason, fallback.Detail }
                .Where(s => !string.IsNullOrWhiteSpace(s))),
        };
    }

    internal static async Task<CpuPowerLimitReport> ProbeAsync(ushort productId, CancellationToken token,
        bool viaService, Func<IntelXtuRequest, CancellationToken, bool, Task<CpuPowerLimitReport>> local,
        Func<IntelXtuRequest, CancellationToken, Task<CpuPowerLimitReport>> service)
    {
        var request = new IntelXtuRequest { ProductId = productId };
        if (!viaService)
        {
            try { return await local(request, token, false).ConfigureAwait(false); }
            catch (AccessRepeatedlyDeniedException) { }
        }
        token.ThrowIfCancellationRequested();
        return await service(request, token).ConfigureAwait(false);
    }

    internal static async Task<CpuPowerLimitReport> ApplyAsync(CpuPowerLimitReport previous, CpuPowerLimitBaseline target,
        bool restore, CancellationToken token, bool extrasOnly = false)
    {
        await BladeFanTelemetryReader.ThermalTransactionGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var request = new IntelXtuRequest
            {
                ProductId = previous.BladeProductId,
                Pl1 = extrasOnly ? null : (decimal)target.Pl1Watts, Pl2 = extrasOnly ? null : (decimal)target.Pl2Watts,
                Restore = restore, Settings = target.Xtu ?? default,
            };
            return previous.XtuViaService
                ? await OpenSynapseServiceClient.SendIntelXtuAsync(request, token).ConfigureAwait(false)
                : await RunAsync(request, token, viaService: false).ConfigureAwait(false);
        }
        catch (Exception error) when (IsComponentFailure(error))
        {
            throw new InvalidOperationException($"Intel XTU: {error.Message}", error);
        }
        finally { BladeFanTelemetryReader.ThermalTransactionGate.Release(); }
    }

    internal static async Task<CpuPowerLimitReport> RunAsync(IntelXtuRequest request, CancellationToken token, bool viaService)
    {
        using var process = await Task.Run(() => StartHost(request, token, viaService), token).ConfigureAwait(false);
        return await RunHostAsync(process, request, TimeSpan.FromSeconds(request.IsWrite ? 25 : 3), token)
            .ConfigureAwait(false);
    }

    internal static async Task<CpuPowerLimitReport> RunHostAsync(Process process, IntelXtuRequest request,
        TimeSpan timeout, CancellationToken token)
    {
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
        var writing = request.IsWrite;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(writing ? CancellationToken.None : token);
        deadline.CancelAfter(timeout);
        using var stdout = process.StandardOutput;
        // The helper writes one JSON line; an inherited pipe handle must not delay its receipt until EOF.
        var output = stdout.ReadLineAsync(deadline.Token).AsTask();
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), deadline.Token)
                .ConfigureAwait(false);
            await process.StandardInput.FlushAsync(deadline.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                if (!writing && AccessRepeatedlyDenied(stage))
                    throw new AccessRepeatedlyDeniedException(stage);
                throw new IOException(error ?? $"XTU host exited ({process.ExitCode}). {stage}");
            }
            return Report(TryReadState(await output.WaitAsync(deadline.Token).ConfigureAwait(false))
                ?? throw new InvalidDataException("Invalid or empty XTU response."), request.ProductId);
        }
        catch (OperationCanceledException) when (writing || !token.IsCancellationRequested)
        {
            // A successful read may already have been written while SDK finalizers keep
            // the helper process alive. Keep its complete response instead of reporting
            // a false timeout and dropping every XTU-backed card.
            if (!writing && !(process.HasExited && process.ExitCode != 0) && output.IsCompletedSuccessfully &&
                TryReadState(output.Result) is { } recovered)
                return Report(recovered, request.ProductId);

            var lastStage = Volatile.Read(ref stage);
            var detail = $"{lastStage} timeout={timeout.TotalSeconds}s";
            if (!string.IsNullOrWhiteSpace(error)) detail += $" {error}";
            if (writing) throw new IOException($"XTU write timed out; hardware state unknown. {detail}");
            if (AccessRepeatedlyDenied(lastStage))
                throw new AccessRepeatedlyDeniedException(detail);
            throw new TimeoutException($"XTU read timed out. {detail}");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Exited between the status check and Kill.
            catch (Win32Exception ex) { LocalDiagnosticLog.Default.TryWrite("cpu-power", $"XTU helper cleanup: {ex.Message}"); }
        }
    }

    private static bool AccessRepeatedlyDenied(string stage) =>
        stage.EndsWith(" wcf=AddressAccessDeniedException repeated=true", StringComparison.Ordinal);

    internal static IntelXtuState? TryReadState(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        IntelXtuState? state;
        try
        {
            state = JsonSerializer.Deserialize<IntelXtuState>(json);
        }
        catch (JsonException)
        {
            return null;
        }

        return state is { Pl1: >= 8 and <= 250, Pl2: >= 8 and <= 250 } ? state : null;
    }

    private static CpuPowerLimitReport Report(IntelXtuState state, ushort productId) =>
        new(CpuPowerLimitAvailability.Available, null,
            (double)state.Pl1, (double)state.Pl2, (double)state.Pl1, (double)state.Pl2,
            (double)state.MaxPl2, state.Locked, VoltageOffsetMillivolts: state.Current.OffsetMillivolts,
            SupportsSeparateLimits: true, MinimumWatts: (double)state.MinPl1, StepWatts: 1,
            Backend: CpuPowerLimitBackend.RazerIntelXtu, BladeProductId: productId, Xtu: state);
}
