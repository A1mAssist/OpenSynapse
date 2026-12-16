using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerDynamicKeystrokeSession : IAsyncDisposable
{
    private readonly RazerDynamicKeystrokeInput _input;
    private readonly RazerDynamicKeystrokeRuntime _runtime;
    private readonly Action<string>? _log;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    private RazerDynamicKeystrokeSession(
        RazerDynamicKeystrokeInput input,
        RazerDynamicKeystrokeRuntime runtime,
        Action<string>? log)
    {
        _input = input;
        _runtime = runtime;
        _log = log;
    }

    internal Task Completion => _input.Completion;
    internal RazerDynamicKeystrokeConfiguration Configuration => _runtime.Configuration;

    internal static async Task<RazerDynamicKeystrokeSession> StartAsync(
        RazerHidDeviceConnection connection,
        RazerDynamicKeystrokeConfiguration configuration,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var input = await RazerDynamicKeystrokeInput.OpenAsync(
            connection, log, cancellationToken).ConfigureAwait(false);
        var runtime = new RazerDynamicKeystrokeRuntime(
            new WindowsMacroInputSink(), log, productId: connection.Definition.ProductId);
        RazerDynamicKeystrokeSession? session = null;
        try
        {
            await runtime.ReplaceConfigurationAsync(configuration, cancellationToken)
                .ConfigureAwait(false);
            session = new RazerDynamicKeystrokeSession(input, runtime, log);
            input.Start(runtime, log);
            return session;
        }
        catch
        {
            try
            {
                if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
                else
                {
                    try { await input.DisposeAsync().ConfigureAwait(false); }
                    catch { /* Preserve the startup failure. */ }
                    try { await runtime.DisposeAsync().ConfigureAwait(false); }
                    catch { /* Preserve the startup failure. */ }
                }
            }
            catch
            {
                // Preserve the original startup failure.
            }
            throw;
        }
    }

    internal Task ReplaceConfigurationAsync(
        RazerDynamicKeystrokeConfiguration configuration,
        CancellationToken cancellationToken) =>
        _runtime.ReplaceConfigurationAsync(configuration, cancellationToken);

    internal Task ReleaseAllAsync() => _runtime.ReleaseAllAsync();

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        try { await _input.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception)
        {
            // A disconnected input is already inert; the runtime release below
            // is the important cleanup for restoring normal keyboard output.
            _log?.Invoke($"dynamic keystroke input cleanup: {exception.Message}");
        }
        try { await _runtime.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { errors.Add(exception); }
        if (errors.Count > 0)
        {
            _log?.Invoke($"dynamic keystroke cleanup failed: {string.Join("; ", errors.Select(error => error.Message))}");
            throw new AggregateException("Dynamic keystroke cleanup failed.", errors);
        }
    }
}
