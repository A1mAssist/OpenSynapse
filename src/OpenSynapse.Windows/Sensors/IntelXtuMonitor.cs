using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Sensors;

// Demand comes from both the dashboard and independent fan loops. Neither waits for WCF.
internal sealed class IntelXtuMonitor : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private ushort _productId;
    private CpuSensorData? _latest;
    private long _sampleTime, _lastDemand, _retryAfter;
    private bool _disposed;

    public void SetBlade(ushort productId)
    {
        lock (_gate)
        {
            if (_disposed || _productId == productId) return;
            _productId = productId;
            _latest = null;
            _retryAfter = 0;
            _session?.Cancel();
        }
    }

    public CpuSensorData? Read()
    {
        lock (_gate)
        {
            if (_disposed || _productId == 0) return null;
            var now = _lastDemand = Environment.TickCount64;
            if (_session == null && now >= _retryAfter)
            {
                var session = _session = new CancellationTokenSource();
                var pid = _productId;
                _ = Task.Run(() => PollAsync(pid, session));
            }
            return now - _sampleTime <= 2500 ? _latest : null;
        }
    }

    private async Task PollAsync(ushort productId, CancellationTokenSource session)
    {
        var token = session.Token;
        try
        {
            var request = new IntelXtuRequest { ProductId = productId, Monitor = true };
            using var process = RazerIntelXtu.StartHost(request, token);
            try
            {
                process.BeginErrorReadLine();
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
                var timeout = TimeSpan.FromSeconds(10);
                while (!token.IsCancellationRequested)
                {
                    var start = Environment.TickCount64;
                    lock (_gate) if (start - _lastDemand > 5000) break;
                    await process.StandardInput.WriteLineAsync("sample").ConfigureAwait(false);
                    var line = await process.StandardOutput.ReadLineAsync().WaitAsync(timeout, token).ConfigureAwait(false);
                    if (line == null) throw new EndOfStreamException();
                    var data = JsonSerializer.Deserialize<CpuSensorData>(line);
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        _sampleTime = start;
                        _latest = data;
                    }
                    timeout = TimeSpan.FromSeconds(2);
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
            finally
            {
                try
                {
                    process.StandardInput.Close(); // EOF lets the helper unregister its own monitor.
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(750)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException or IOException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (RazerIntelXtu.IsComponentFailure(error) || error is TimeoutException)
        {
            lock (_gate) if (!token.IsCancellationRequested) _retryAfter = Environment.TickCount64 + 30000;
        }
        finally
        {
            lock (_gate)
            {
                _latest = null;
                _session = null;
                session.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _session?.Cancel();
        }
    }
}
