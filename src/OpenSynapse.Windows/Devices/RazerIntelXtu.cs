using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.Windows.Devices;

internal static partial class RazerIntelXtu
{
    internal static async Task<CpuPowerLimitReport> ReadAsync(ushort productId, CancellationToken token)
    {
        var platform = IntelXtuPlatform.For(productId);
        if (platform is null || !IsIntel) return await CpuPowerLimitBroker.ReadAsync(token).ConfigureAwait(false);

        var install = false;
        string? reason = null;
        try
        {
            install = await Task.Run(() => Components(platform), token).ConfigureAwait(false) != (true, true);
            if (!install)
                return await RunAsync(new IntelXtuRequest { ProductId = productId }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsComponentFailure(error))
        {
            reason = $"Intel XTU: {error.Message}";
        }

        // Only a probe may fall back. A failed/uncertain SDK write is never retried over MSR.
        var fallback = await CpuPowerLimitBroker.ReadAsync(token).ConfigureAwait(false);
        if (reason is not null)
            LocalDiagnosticLog.Default.TryWrite("cpu-power", $"pid={productId:X4} {reason} fallback={fallback.Backend}/{fallback.Availability}");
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
        var errors = process.StandardError.ReadToEndAsync();
        // After dispatch, let a write verify or roll back even if the page was closed.
        var writing = request.Pl1.HasValue;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(writing ? CancellationToken.None : token);
        deadline.CancelAfter(TimeSpan.FromSeconds(writing ? 25 : 12));
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (writing || !token.IsCancellationRequested)
        {
            throw new IOException(writing ? "XTU write timed out; hardware state unknown." : "XTU read timed out.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Exited between the status check and Kill.
        }
        if (process.ExitCode != 0)
        {
            var detail = (await errors.ConfigureAwait(false)).Trim();
            throw new IOException(detail.Length == 0 ? $"XTU host exited ({process.ExitCode})." : detail);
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
