using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal sealed partial class MacroRuntime
{
    private Func<ProfileSwitchRequest, CancellationToken, Task>? _profileSwitchHandler;
    private Task _profileSwitchCompletion = Task.CompletedTask;
    private readonly CancellationTokenSource _profileSwitchCancellation = new();

    internal Func<ProfileSwitchRequest, CancellationToken, Task>? ProfileSwitchHandler
    {
        get { lock (_gate) return _profileSwitchHandler; }
        set
        {
            MacroInputHook? detached = null;
            lock (_gate)
            {
                if (_disposed) return;
                _profileSwitchHandler = value;
                if (CanDetachHookLocked()) detached = DetachHookLocked();
                else EnsureHookLocked();
            }
            DisposeHook(detached);
        }
    }

    private bool CanRunMacro(MacroDefinition macro) =>
        ProfileSwitchActionCatalog.IsProfileSwitch(macro.Id)
            ? _profileSwitchHandler is not null
            : macro.Steps.Count > 0;

    // Queue while holding _gate, so Task.Run scheduling cannot reorder physical presses.
    private Task QueueProfileSwitchLocked(ProfileSwitchRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_profileSwitchHandler is not { } handler) return Task.CompletedTask;
        if (_recording is not null || _recordingPending)
            throw new InvalidOperationException("A macro recording is in progress; playback cannot start.");

        var previous = _profileSwitchCompletion;
        var lifetime = _profileSwitchCancellation.Token;
        return _profileSwitchCompletion = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); }
            catch { /* A failed request must not prevent the next switch. */ }
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
            cancellation.Token.ThrowIfCancellationRequested();
            // Independent of _playbackCompletion: the app may stop playback and reload bindings here.
            await handler(request, cancellation.Token).ConfigureAwait(false);
        });
    }

    private async Task ObserveProfileSwitchAsync(Task request)
    {
        try { await request.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception) { Error?.Invoke(exception.Message); }
    }

    private bool TryHandleProfileSwitchInput(MacroInputEvent value)
    {
        MacroInputHook? detached = null;
        lock (_gate)
        {
            var key = KeyOf(value.Input);
            if (!_suppressedInputs.TryGetValue(key, out var suppressed) ||
                !ProfileSwitchActionCatalog.IsProfileSwitch(suppressed.MacroId))
                return false;
            if (value.IsDown) return true;

            _suppressedInputs.Remove(key);
            if (CanDetachHookLocked()) detached = DetachHookLocked();
        }
        if (detached is not null) _ = Task.Run(() => DisposeHook(detached));
        return true;
    }
}
