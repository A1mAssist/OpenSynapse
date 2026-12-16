using System.Threading.Channels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public enum RazerCommandDialRotation
{
    Left = -1,
    Right = 1,
}

public sealed record RazerCommandDialRuntimeConfiguration(
    ushort ProductId,
    string ActiveModeUid,
    IReadOnlyList<RazerCommandDialCustomMode> CustomModes,
    IReadOnlyList<RazerKnobStage> BuiltInStages,
    IReadOnlyList<MacroDefinition> Macros);

/// <summary>
/// Output boundary for host-executed dial actions. Tests use a deterministic fake;
/// production reuses the existing SendInput sink and MacroRuntime.
/// </summary>
public interface IRazerCommandDialOutput : IAsyncDisposable
{
    void UpdateMacros(IReadOnlyList<MacroDefinition> macros);
    Task SendAsync(MacroStep step, CancellationToken token);
    Task PlayMacroAsync(MacroDefinition macro, CancellationToken token);
    void StopCurrent();
    Task ReleaseAllAsync(CancellationToken token);
}

internal sealed class RazerCommandDialWindowsOutput : IRazerCommandDialOutput
{
    private readonly IMacroInputSink _sink;
    private readonly MacroRuntime _macros;

    internal RazerCommandDialWindowsOutput(IMacroInputSink? sink = null)
    {
        _sink = sink ?? new WindowsMacroInputSink();
        _macros = new MacroRuntime(sink: _sink, installInputHooks: false);
    }

    public void UpdateMacros(IReadOnlyList<MacroDefinition> macros)
    {
        _macros.StopPlayback();
        _macros.UpdateMacros(macros.Select(MacroDocumentService.Clone).ToArray());
    }

    public Task SendAsync(MacroStep step, CancellationToken token) =>
        _sink.SendAsync(step, token);

    public Task PlayMacroAsync(MacroDefinition macro, CancellationToken token)
    {
        var clone = MacroDocumentService.Clone(macro);
        clone.PlaybackMode = MacroPlaybackMode.Once;
        return _macros.PlayAsync(clone, token);
    }

    public void StopCurrent() => _macros.StopPlayback();

    public async Task ReleaseAllAsync(CancellationToken token)
    {
        _macros.StopPlayback();
        await _sink.ReleaseAllAsync(token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _macros.StopPlayback();
        _macros.Dispose();
        try
        {
            await _sink.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}

/// <summary>
/// Host runtime for BlackWidow V4 Pro (028D) custom Command Dial modes. It only
/// runs while a custom mode is active and enabled, serializes each rotation action,
/// and cancels/releases in-flight output on mode/profile/device replacement.
/// </summary>
public sealed class RazerCommandDialRuntime : IAsyncDisposable
{
    private readonly IRazerCommandDialOutput _output;
    private readonly Action<string>? _log;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly Channel<RotationRequest> _queue = Channel.CreateUnbounded<RotationRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Task _worker;
    private RazerCommandDialRuntimeConfiguration? _configuration;
    private RazerCommandDialCustomMode? _activeMode;
    private CancellationTokenSource _actionCancellation = new();
    private Task _activeAction = Task.CompletedTask;
    private long _generation;
    private bool _paused;
    private bool _disposed;

    private readonly record struct RotationRequest(long Generation, RazerCommandDialRotation Direction);

    public RazerCommandDialRuntime(
        ushort productId,
        IRazerCommandDialOutput? output = null,
        Action<string>? log = null)
    {
        if (!RazerCommandDialProfile.Supports(productId))
            throw new NotSupportedException(
                "Custom Command Dial playback is enabled only for BlackWidow V4 Pro (028D).");
        ProductId = RazerProductAliases.Canonical(productId);
        _output = output ?? new RazerCommandDialWindowsOutput();
        _log = log;
        _worker = Task.Run(RunAsync);
    }

    public ushort ProductId { get; }

    public bool IsHostActive
    {
        get
        {
            lock (_sync) return _activeMode is not null;
        }
    }

    public string ActiveModeUid
    {
        get
        {
            lock (_sync) return _configuration?.ActiveModeUid ?? string.Empty;
        }
    }

    public bool HasCustomModes
    {
        get
        {
            lock (_sync) return _configuration is { CustomModes.Count: > 0 };
        }
    }

    public bool HasAnyCustomModes =>
        HasCustomModes;

    public RazerCommandDialRuntimeConfiguration? Configuration
    {
        get
        {
            lock (_sync) return _configuration;
        }
    }

    public async Task ConfigureAsync(
        RazerCommandDialRuntimeConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (RazerProductAliases.Canonical(configuration.ProductId) != ProductId)
            throw new NotSupportedException(
                "A Command Dial runtime cannot switch to another product id.");

        var normalized = RazerCommandDialProfile.NormalizeAndValidate(
            new RazerCommandDialSettings
            {
                ActiveModeUid = configuration.ActiveModeUid,
                CustomModes = configuration.CustomModes.ToList(),
            },
            configuration.ProductId);
        var copy = new RazerCommandDialRuntimeConfiguration(
            ProductId,
            normalized.ActiveModeUid,
            normalized.CustomModes,
            configuration.BuiltInStages.ToArray(),
            configuration.Macros.Select(MacroDocumentService.Clone).ToArray());

        CancellationTokenSource previousCancellation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previousCancellation = _actionCancellation;
            _actionCancellation = new CancellationTokenSource();
            _generation++;
            _activeMode = null;
        }

        previousCancellation.Cancel();
        _output.StopCurrent();
        var entered = false;
        try
        {
            await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            try
            {
                await _output.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _log?.Invoke($"command dial release failed: {exception.Message}");
            }
            _output.UpdateMacros(copy.Macros);
            lock (_sync)
            {
                if (_disposed) return;
                _configuration = copy;
                _activeMode = _paused ? null : normalized.CustomModes.FirstOrDefault(mode =>
                    mode.IsEnabled &&
                    string.Equals(mode.Uid, normalized.ActiveModeUid, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            if (entered) _executionGate.Release();
            previousCancellation.Dispose();
        }
    }

    public async Task PauseAsync()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            if (_disposed || _paused) return;
            _paused = true;
            _generation++;
            _activeMode = null;
            previous = _actionCancellation;
            _actionCancellation = new CancellationTokenSource();
        }

        previous.Cancel();
        while (_queue.Reader.TryRead(out _)) { }
        _output.StopCurrent();
        try
        {
            await _executionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _output.StopCurrent();
                await _output.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _executionGate.Release();
            }
        }
        catch (Exception exception)
        {
            _log?.Invoke($"command dial pause release failed: {exception.Message}");
        }
        finally
        {
            previous.Dispose();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_disposed || !_paused) return;
            _paused = false;
            _generation++;
            _activeMode = _configuration?.CustomModes.FirstOrDefault(mode =>
                mode.IsEnabled &&
                string.Equals(mode.Uid, _configuration.ActiveModeUid, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Processes one signed horizontal wheel delta. Positive is right.</summary>
    public void HandleRotation(int wheelDelta)
    {
        if (wheelDelta == 0) return;
        var direction = wheelDelta > 0
            ? RazerCommandDialRotation.Right
            : RazerCommandDialRotation.Left;
        var steps = Math.Clamp(Math.Abs(wheelDelta) / 120, 1, 8);
        for (var index = 0; index < steps; index++) Enqueue(direction);
    }

    public void HandleRotation(RazerCommandDialRotation direction) => Enqueue(direction);

    private void Enqueue(RazerCommandDialRotation direction)
    {
        lock (_sync)
        {
            if (_disposed || _paused || _activeMode is null) return;
            _queue.Writer.TryWrite(new RotationRequest(_generation, direction));
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (var request in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await _executionGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    RazerCommandDialAction action;
                    CancellationToken token;
                    lock (_sync)
                    {
                        if (_disposed || _paused || request.Generation != _generation ||
                            _activeMode is null)
                            continue;
                        action = request.Direction == RazerCommandDialRotation.Right
                            ? _activeMode.Right
                            : _activeMode.Left;
                        token = _actionCancellation.Token;
                    }
                    if (action.Kind == RazerCommandDialActionKind.Disabled) continue;
                    var task = ExecuteActionAsync(action, token);
                    lock (_sync) _activeAction = task;
                    try
                    {
                        await task.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception exception)
                    {
                        _log?.Invoke($"command dial action failed: {exception.Message}");
                    }
                    finally
                    {
                        lock (_sync) _activeAction = Task.CompletedTask;
                    }
                }
                finally
                {
                    _executionGate.Release();
                }
            }
        }
        catch (Exception exception) when (!_disposed)
        {
            _log?.Invoke($"command dial worker stopped: {exception.Message}");
        }
    }

    private async Task ExecuteActionAsync(
        RazerCommandDialAction action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (action.Kind)
        {
            case RazerCommandDialActionKind.Disabled:
                return;
            case RazerCommandDialActionKind.Keyboard:
                await ExecuteKeyboardAsync(action, token).ConfigureAwait(false);
                return;
            case RazerCommandDialActionKind.MouseButton:
                await TapAsync(new MacroInput
                {
                    Kind = MacroInputKind.MouseButton,
                    MouseButton = (int)action.MouseButton,
                }, token).ConfigureAwait(false);
                return;
            case RazerCommandDialActionKind.Media:
                await TapAsync(new MacroInput
                {
                    Kind = MacroInputKind.Keyboard,
                    VirtualKey = MediaVirtualKey(action.MediaKey),
                    Extended = true,
                }, token).ConfigureAwait(false);
                return;
            case RazerCommandDialActionKind.Macro:
                RazerCommandDialRuntimeConfiguration? configuration;
                lock (_sync) configuration = _configuration;
                var macro = configuration?.Macros.FirstOrDefault(item =>
                    item.Enabled &&
                    string.Equals(item.Id, action.MacroId, StringComparison.Ordinal));
                if (macro is null)
                {
                    _log?.Invoke(
                        $"command dial macro '{action.MacroId}' is missing or disabled.");
                    return;
                }
                var clone = MacroDocumentService.Clone(macro);
                clone.PlaybackMode = MacroPlaybackMode.Once;
                await _output.PlayMacroAsync(clone, token).ConfigureAwait(false);
                return;
            default:
                throw new InvalidDataException(
                    $"Unsupported Command Dial action kind {action.Kind}.");
        }
    }

    private async Task ExecuteKeyboardAsync(
        RazerCommandDialAction action, CancellationToken token)
    {
        var pressedModifiers = new List<MacroInput>(4);
        var key = new MacroInput
        {
            Kind = MacroInputKind.Keyboard,
            VirtualKey = action.VirtualKey,
            Extended = action.Extended,
        };
        var keyPressed = false;
        try
        {
            foreach (var modifier in ModifierInputs(action.Modifiers))
            {
                token.ThrowIfCancellationRequested();
                await _output.SendAsync(Step(modifier, isDown: true), token)
                    .ConfigureAwait(false);
                pressedModifiers.Add(modifier);
            }
            token.ThrowIfCancellationRequested();
            await _output.SendAsync(Step(key, isDown: true), token).ConfigureAwait(false);
            keyPressed = true;
            await _output.SendAsync(Step(key, isDown: false), token).ConfigureAwait(false);
            keyPressed = false;
        }
        finally
        {
            if (keyPressed)
                await TrySendAsync(Step(key, isDown: false)).ConfigureAwait(false);
            for (var index = pressedModifiers.Count - 1; index >= 0; index--)
                await TrySendAsync(Step(pressedModifiers[index], isDown: false))
                    .ConfigureAwait(false);
        }
    }

    private async Task TapAsync(MacroInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await _output.SendAsync(Step(input, isDown: true), token).ConfigureAwait(false);
        try
        {
            await _output.SendAsync(Step(input, isDown: false), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TrySendAsync(Step(input, isDown: false)).ConfigureAwait(false);
            throw;
        }
    }

    private async Task TrySendAsync(MacroStep step)
    {
        try
        {
            await _output.SendAsync(step, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _log?.Invoke($"command dial release failed: {exception.Message}");
        }
    }

    private static MacroStep Step(MacroInput input, bool isDown) => new()
    {
        Kind = MacroStepKind.Input,
        Input = input,
        IsDown = isDown,
    };

    private static IEnumerable<MacroInput> ModifierInputs(RazerCommandDialModifiers modifiers)
    {
        if ((modifiers & RazerCommandDialModifiers.Control) != 0)
            yield return new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0xA2 };
        if ((modifiers & RazerCommandDialModifiers.Shift) != 0)
            yield return new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0xA0 };
        if ((modifiers & RazerCommandDialModifiers.Alt) != 0)
            yield return new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0xA4 };
        if ((modifiers & RazerCommandDialModifiers.Windows) != 0)
            yield return new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0x5B };
    }

    private static int MediaVirtualKey(RazerCommandDialMediaKey key) => key switch
    {
        RazerCommandDialMediaKey.Mute => 0xAD,
        RazerCommandDialMediaKey.VolumeDown => 0xAE,
        RazerCommandDialMediaKey.VolumeUp => 0xAF,
        RazerCommandDialMediaKey.PlayPause => 0xB3,
        RazerCommandDialMediaKey.NextTrack => 0xB0,
        RazerCommandDialMediaKey.PreviousTrack => 0xB1,
        _ => throw new InvalidDataException($"Unsupported Command Dial media key {key}."),
    };

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _activeMode = null;
            cancellation = _actionCancellation;
        }
        cancellation.Cancel();
        _queue.Writer.TryComplete();
        _output.StopCurrent();
        try
        {
            await _worker.ConfigureAwait(false);
        }
        catch
        {
        }
        try
        {
            await _executionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await _output.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _executionGate.Release();
            }
        }
        catch (Exception exception)
        {
            _log?.Invoke($"command dial shutdown release failed: {exception.Message}");
        }
        try
        {
            await _output.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        cancellation.Dispose();
        _executionGate.Dispose();
    }
}
