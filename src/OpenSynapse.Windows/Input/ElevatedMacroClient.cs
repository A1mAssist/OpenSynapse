using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Sends injection requests to the elevated macro agent.
///
/// Every call fails soft: when the agent is missing or refuses a request the
/// caller keeps using its own SendInput path, so the app still works on
/// machines where the task was never installed.
/// </summary>
public sealed class ElevatedMacroClient : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<CancellationToken, Task<Stream>> _connect;
    private readonly Action<string>? _diagnostic;
    private bool _disposed;

    public ElevatedMacroClient(Action<string>? diagnostic = null) : this(ConnectAsync, diagnostic)
    {
    }

    internal ElevatedMacroClient(Func<CancellationToken, Task<Stream>> connect, Action<string>? diagnostic = null)
    {
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _diagnostic = diagnostic;
    }

    /// <summary>
    /// True when the agent answered a ping, so the caller knows the elevated
    /// path is usable before switching playback over to it.
    /// </summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            new ElevatedMacroRequest { Kind = ElevatedMacroCommandKind.Ping },
            cancellationToken).ConfigureAwait(false);
        return response?.Ok == true;
    }

    /// <summary>
    /// True when the agent answers and runs above the app's integrity level.
    ///
    /// A task that was registered without elevation, or that ran under a
    /// different account, would fail the same way the app's own SendInput
    /// call does, so the app checks the reported level before it routes
    /// macro output there.
    /// </summary>
    public async Task<bool> IsElevatedAsync(
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var response = await SendAsync(
            new ElevatedMacroRequest { Kind = ElevatedMacroCommandKind.Ping },
            cancellationToken,
            timeout).ConfigureAwait(false);
        return response?.Ok == true &&
            ProcessIntegrityLevel.IsElevated(response.IntegrityLevel);
    }

    public Task<ElevatedMacroResponse?> SendInputAsync(
        MacroInput input,
        bool isDown,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SendAsync(
            new ElevatedMacroRequest
            {
                Kind = ElevatedMacroCommandKind.Input,
                Input = input,
                IsDown = isDown,
            },
            cancellationToken);
    }

    public Task<ElevatedMacroResponse?> SendMouseMoveAsync(
        MacroMouseMoveMode mode,
        int x,
        int y,
        CancellationToken cancellationToken = default)
    {
        return SendAsync(
            new ElevatedMacroRequest
            {
                Kind = ElevatedMacroCommandKind.MouseMove,
                MouseMoveMode = mode,
                X = x,
                Y = y,
            },
            cancellationToken);
    }

    public Task<ElevatedMacroResponse?> SendTextAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SendAsync(
            new ElevatedMacroRequest
            {
                Kind = ElevatedMacroCommandKind.Text,
                Text = text,
            },
            cancellationToken);
    }

    public Task<ElevatedMacroResponse?> ReleaseAllAsync(
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null) =>
        SendAsync(
            new ElevatedMacroRequest { Kind = ElevatedMacroCommandKind.ReleaseAll },
            cancellationToken,
            timeout);

    public Task<ElevatedMacroResponse?> StopAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            new ElevatedMacroRequest { Kind = ElevatedMacroCommandKind.Shutdown },
            cancellationToken);

    private async Task<ElevatedMacroResponse?> SendAsync(
        ElevatedMacroRequest request,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (_disposed)
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout ?? RequestTimeout);

            await using var pipe = await _connect(timeoutSource.Token).ConfigureAwait(false);

            using var writer = new StreamWriter(
                pipe,
                new UTF8Encoding(false),
                4096,
                leaveOpen: true)
            {
                AutoFlush = true,
            };
            using var reader = new StreamReader(
                pipe,
                new UTF8Encoding(false),
                detectEncodingFromByteOrderMarks: false,
                4096,
                leaveOpen: true);

            await writer.WriteLineAsync(
                JsonSerializer.Serialize(request, SerializerOptions).AsMemory(),
                timeoutSource.Token).ConfigureAwait(false);

            var line = await reader.ReadLineAsync(timeoutSource.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line) ||
                line.Length > ElevatedMacroProtocol.MaximumMessageLength)
            {
                return null;
            }

            var response = JsonSerializer.Deserialize<ElevatedMacroResponse>(line, SerializerOptions);
            if (response?.Version != ElevatedMacroProtocol.Version)
            {
                _diagnostic?.Invoke("The macro agent returned an incompatible protocol version.");
                return null;
            }
            if (!response.Ok)
                _diagnostic?.Invoke($"Macro agent {request.Kind} rejected: {response.Error}");
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _diagnostic?.Invoke($"Macro agent {request.Kind} timed out.");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or TimeoutException or UnauthorizedAccessException or
                InvalidOperationException or JsonException or ObjectDisposedException)
        {
            _diagnostic?.Invoke($"Macro agent {request.Kind} failed: {exception.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeClientStream(
            ".",
            ElevatedMacroProtocol.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
            if (!ElevatedMacroPeer.IsTrustedServer(pipe))
            {
                throw new IOException(
                    "The macro agent pipe failed server identity validation.");
            }

            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }
}
