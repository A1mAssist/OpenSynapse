using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

/// <summary>
/// Owns one OpenSynapse.ThxHelper child process and its JSON-line pipe.
/// Callers do the admission check; this class only serializes requests.
/// </summary>
internal sealed class ThxHelperProcess : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<ProcessStartInfo>? _startInfoFactory;
    internal ThxHelperProcess(Func<ProcessStartInfo>? startInfoFactory = null) => _startInfoFactory = startInfoFactory;
    private Process? _process;
    private StreamWriter? _input;
    private StreamReader? _output;
    private CancellationTokenSource? _idleCancellation;
    private DateTimeOffset _lastRequestAt;

    internal async Task<ThxAudioStatus> SendAsync(
        ThxAudioHelperRequest request,
        CancellationToken cancellationToken)
    {
        var response = await SendResponseAsync(request, cancellationToken).ConfigureAwait(false);
        return response.Status ?? new ThxAudioStatus(
            ThxAudioAvailability.ComponentsUnavailable, response.Error ?? "ThxHelperInvalidResponse", null);
    }

    internal async Task<SeirenMiniAudioStatus> SendMicrophoneAsync(
        ThxAudioHelperRequest request, CancellationToken cancellationToken)
    {
        var response = await SendResponseAsync(request, cancellationToken).ConfigureAwait(false);
        return response.Microphone ?? new SeirenMiniAudioStatus(null, response.Error ?? "SeirenMiniUnavailable");
    }

    private static ThxAudioHelperResponse Failure(string error) => new(
        ThxAudioHelperProtocol.Version, false, null, error);

    private async Task<ThxAudioHelperResponse> SendResponseAsync(
        ThxAudioHelperRequest request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancelIdleStop();
        try
        {
            var error = await EnsureHelperAsync(cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return Failure(error);
            }

            try
            {
                await _input!.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
                var line = await ReadProtocolResponseAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    await StopHelperAsync().ConfigureAwait(false);
                    return Failure("ThxHelperExited");
                }

                var response = JsonSerializer.Deserialize<ThxAudioHelperResponse>(line);
                if (response?.Version == ThxAudioHelperProtocol.Version &&
                    (response.Status is not null || response.Microphone is not null))
                {
                    if (!response.Ok)
                    {
                        await StopHelperAsync().ConfigureAwait(false);
                    }
                    return response;
                }

                await StopHelperAsync().ConfigureAwait(false);
                return Failure(response?.Error ?? "ThxHelperInvalidResponse");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await StopHelperAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                await StopHelperAsync().ConfigureAwait(false);
                return Failure($"ThxHelperFailed:{exception.Message}");
            }
        }
        finally
        {
            _lastRequestAt = DateTimeOffset.UtcNow;
            if (_process is { HasExited: false })
            {
                ScheduleIdleStop();
            }
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    internal async Task ResetAsync()
    {
        CancelIdleStop();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A request finishing while we waited may have scheduled a new idle stop.
            CancelIdleStop();
            await StopHelperAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> EnsureHelperAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false } && _input is not null && _output is not null)
        {
            return null;
        }

        await StopHelperAsync().ConfigureAwait(false);
        var path = Path.Combine(AppContext.BaseDirectory, ThxAudioHelperProtocol.ExecutableName);
        if (_startInfoFactory is null && !File.Exists(path))
        {
            return "ThxHelperMissing";
        }

        var startInfo = _startInfoFactory?.Invoke() ?? new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false, true),
            WorkingDirectory = AppContext.BaseDirectory,
        };
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
        {
            process.Dispose();
            return "ThxHelperStartFailed";
        }

        _process = process;
        _input = process.StandardInput;
        _output = process.StandardOutput;
        _ = DrainErrorsAsync(process.StandardError);
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private async Task<string?> ReadProtocolResponseAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            while (await _output!.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
            {
                var marker = line.LastIndexOf(
                    ThxAudioHelperProtocol.ResponsePrefix, StringComparison.Ordinal);
                if (marker >= 0)
                {
                    return line[(marker + ThxAudioHelperProtocol.ResponsePrefix.Length)..];
                }

                var candidate = line.TrimStart();
                if (candidate.StartsWith('{'))
                {
                    return candidate;
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("THX helper did not respond in time.");
        }
    }

    private static async Task DrainErrorsAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is not null)
            {
            }
        }
        catch (Exception)
        {
            // The request pipe remains authoritative.
        }
    }

    private async Task StopHelperAsync()
    {
        var process = _process;
        _process = null;
        _input = null;
        _output = null;
        if (process is null)
        {
            return;
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception)
        {
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private void ScheduleIdleStop()
    {
        CancelIdleStop();
        var cancellation = new CancellationTokenSource();
        _idleCancellation = cancellation;
        _ = StopIfIdleAsync(cancellation.Token);
    }

    private void CancelIdleStop()
    {
        var cancellation = Interlocked.Exchange(ref _idleCancellation, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private async Task StopIfIdleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(IdleTimeout, cancellationToken).ConfigureAwait(false);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (DateTimeOffset.UtcNow - _lastRequestAt >= IdleTimeout)
                {
                    await StopHelperAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
