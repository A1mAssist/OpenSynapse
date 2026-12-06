using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal readonly record struct MacroPlaybackTarget(nint Window, uint ProcessId);

/// <summary>
/// Advances once per playback so a sink wrapped by a driver-specific sink can
/// still tell that a new playback started and re-probe a route it downgraded.
/// </summary>
internal static class MacroPlaybackEpoch
{
    private static long _current;

    internal static long Current => Volatile.Read(ref _current);

    internal static void Advance() => Interlocked.Increment(ref _current);
}

internal sealed partial class MacroRuntime
{
    private sealed class PlaybackSession(CancellationTokenSource cancellation)
    {
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal MacroPlaybackTarget? Target { get; set; }
        internal string? StopReason { get; set; }
        internal MacroPlaybackAction? Action { get; set; }
        internal int ActionIndex { get; set; }
        internal int CompletedActions { get; set; }
    }

    internal Func<MacroPlaybackTarget>? PlaybackTargetProvider { get; set; }

    public void SetPlaybackShortcuts(MacroInput? start, MacroInput? stop)
    {
        MacroInputHook? hookToDispose = null;
        lock (_gate)
        {
            _playbackStartShortcut = NormalizePlaybackShortcut(start);
            _playbackStopShortcut = NormalizePlaybackShortcut(stop) ?? CreateDefaultStopShortcut();
            _playbackStartHotkeyHeld = false;
            _playbackStopHotkeyHeld = false;
            if (CanDetachHookLocked())
            {
                hookToDispose = DetachHookLocked();
            }
            else
            {
                EnsureHookLocked();
            }
        }

        DisposeHook(hookToDispose);
    }

    public Task PlayAsync(MacroDefinition macro, CancellationToken cancellationToken = default) =>
        PlayAsync(macro, MacroModifierKeys.None, cancellationToken);

    public async Task PlayAsync(
        MacroDefinition macro,
        MacroModifierKeys triggerModifiers,
        CancellationToken cancellationToken = default,
        MacroTrigger? trigger = null,
        bool usesDeviceLayer = false)
    {
        ArgumentNullException.ThrowIfNull(macro);
        cancellationToken.ThrowIfCancellationRequested();
        if (ProfileSwitchActionCatalog.TargetOf(macro.Id) is { } target)
        {
            Task request;
            lock (_gate) request = QueueProfileSwitchLocked(target, cancellationToken);
            await request.ConfigureAwait(false);
            return;
        }
        var playbackMode = macro.EffectivePlaybackMode(trigger);
        var repeatUntilStopped = playbackMode == MacroPlaybackMode.RepeatUntilStopped;
        IReadOnlyDictionary<string, MacroDefinition> macroMap;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            macroMap = _macroMap;
        }
        var plan = MacroPlaybackPlan.Build(
            macro,
            macroMap,
            playbackMode,
            macro.EffectiveRepeatCount(trigger));

        if (plan.Actions.Count == 0)
        {
            return;
        }

        if (plan.Warnings.Count > 0)
        {
            // A missing or cyclic reference must not play a half-executed
            // macro. Surface it as a failure and leave the desktop untouched.
            throw new InvalidOperationException(string.Join(Environment.NewLine, plan.Warnings));
        }

        if (plan.HasUnsupportedHoldPlacement)
        {
            // A held key survives the plan, so it cannot be repeated or looped.
            throw new InvalidOperationException(
                "A held input can only be used by a single-playback macro outside a loop.");
        }

        PlaybackSession playback;
        Task previous;
        bool hookStarted;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_recording is not null || _recordingPending)
            {
                throw new InvalidOperationException(
                    "A macro recording is in progress; playback cannot start.");
            }

            if (_playback is { } replaced)
            {
                replaced.StopReason ??= "replaced";
                replaced.Cancellation.Cancel();
            }
            previous = _playbackCompletion;
            playback = new PlaybackSession(
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
            _playback = playback;
            _playbackCompletion = completed.Task;
            _isPlaying = true;
            _isPaused = false;
            _isHolding = false;
            _heldInputs = null;
            _resumePlayback?.TrySetResult();
            _resumePlayback = null;
            _activePlaybackMacroId = macro.Id;
            _activePlaybackUsesDeviceLayer = usesDeviceLayer;
            // Manual playback also needs the hook so the stop shortcut can
            // stop it even when no macro has a trigger.
            hookStarted = EnsureHookLocked();
        }
        IReadOnlyList<MacroInput> releasedModifiers = [];
        IReadOnlyList<MacroInput> heldInputs = [];
        var result = "completed";
        Exception? failure = null;

        try
        {
            // Even a cancelled replacement waits for the earlier owner's key-up.
            await previous.ConfigureAwait(false);
            playback.Cancellation.Token.ThrowIfCancellationRequested();
            try
            {
                if (!hookStarted)
                    throw new InvalidOperationException(
                        "The macro input hook could not be started.");
                await WaitForHookReadyAsync(playback.Cancellation.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                playback.StopReason ??= "input-hook-failed";
                throw;
            }
            MacroPlaybackEpoch.Advance();
            await RetryPendingOutputReleasesAsync(playback.Cancellation.Token).ConfigureAwait(false);
            playback.Target = ReadPlaybackTarget();
            _log?.Invoke(
                $"playback started id={macro.Id} actions={plan.Actions.Count} " +
                $"kinds={string.Join(",", plan.Actions.Select(action => action.Kind).Distinct())} " +
                $"window=0x{playback.Target.Value.Window:X} process={playback.Target.Value.ProcessId}");

            PlaybackStateChanged?.Invoke();
            PlaybackStarted?.Invoke(macro, trigger?.Mode, playbackMode);
            releasedModifiers = await ReleaseTriggerModifiersAsync(triggerModifiers).ConfigureAwait(false);
            do
            {
                EnsurePlaybackTarget(playback);
                heldInputs = await ExecutePlanAsync(plan, playback).ConfigureAwait(false);
                if (heldInputs.Count > 0)
                {
                    break;
                }

                if (!repeatUntilStopped)
                {
                    break;
                }

                // Yield between cycles so a macro with no delays cannot pin a
                // core while still repeating immediately.
                await Task.Delay(10, playback.Cancellation.Token).ConfigureAwait(false);
            }
            while (true);

            if (heldInputs.Count > 0)
            {
                // The plan finished with keys still down. Keep ownership here
                // instead of releasing immediately, so a Hold trigger can hold
                // the key for as long as the user holds the trigger.
                lock (_gate)
                {
                    if (ReferenceEquals(_playback, playback))
                    {
                        _isHolding = true;
                        _heldInputs = heldInputs;
                    }
                }
                PlaybackStateChanged?.Invoke();
                _log?.Invoke(
                    $"hold engaged macro={macro.Id} keys={heldInputs.Count}");
                while (true)
                {
                    await Task.Delay(HoldReleaseCheckMilliseconds, playback.Cancellation.Token)
                        .ConfigureAwait(false);
                    EnsurePlaybackTarget(playback);
                }
            }
        }
        catch (OperationCanceledException) when (playback.Cancellation.IsCancellationRequested)
        {
            result = playback.StopReason ??
                (trigger?.Mode is MacroTriggerMode.Hold or MacroTriggerMode.HoldRepeat
                    ? "trigger-released" : "cancelled");
            throw;
        }
        catch (Exception exception)
        {
            failure = exception;
            result = playback.StopReason ?? (playback.Action?.Kind is
                MacroPlaybackActionKind.KeyDown or MacroPlaybackActionKind.KeyUp or
                MacroPlaybackActionKind.MouseButtonDown or MacroPlaybackActionKind.MouseButtonUp or
                MacroPlaybackActionKind.MouseWheel or MacroPlaybackActionKind.MouseMove or
                MacroPlaybackActionKind.Text ? "input-failed" : "failed");
            throw;
        }
        finally
        {
            await RestoreTriggerModifiersAsync(releasedModifiers).ConfigureAwait(false);
            if (heldInputs.Count > 0)
            {
                // Release exactly what this playback pressed. ReleaseAllAsync
                // would also drop keys a turbo or another playback owns.
                await ReleaseInputsAsync(heldInputs, playback).ConfigureAwait(false);
                _log?.Invoke(
                    $"hold released macro={macro.Id} keys={heldInputs.Count}");
            }

            if (playback.Cancellation.IsCancellationRequested)
            {
                // Stop/cancel must not leave a failed key-up for the next
                // playback. An ordinary playback failure keeps the existing
                // retry-before-next-playback behavior.
                await FlushPendingOutputReleasesAsync().ConfigureAwait(false);
            }

            MacroInputHook? hookToDispose = null;
            lock (_gate)
            {
                if (ReferenceEquals(_playback, playback))
                {
                    _playback = null;
                    _isPlaying = false;
                    _isPaused = false;
                    _isHolding = false;
                    _heldInputs = null;
                    _activePlaybackMacroId = null;
                    _activePlaybackUsesDeviceLayer = false;
                    _resumePlayback?.TrySetResult();
                    _resumePlayback = null;
                    if (CanDetachHookLocked())
                    {
                        hookToDispose = DetachHookLocked();
                    }
                    else
                    {
                        EnsureHookLocked();
                    }
                }
                playback.Cancellation.Dispose();
            }
            DisposeHook(hookToDispose);
            completed.TrySetResult();
            var input = playback.Action?.Input;
            _log?.Invoke(
                $"playback finished id={macro.Id} result={result} " +
                $"action={playback.ActionIndex}/{plan.Actions.Count} kind={playback.Action?.Kind} " +
                $"completed={playback.CompletedActions} " +
                $"vk=0x{input?.VirtualKey ?? 0:X2} scan=0x{input?.ScanCode ?? 0:X2} " +
                $"mouse={input?.MouseButton ?? 0}" +
                (failure is null ? string.Empty :
                    $" error={failure.GetType().Name}: {failure.Message}"));
            PlaybackStateChanged?.Invoke();
        }
    }

    public void StopPlayback() => StopPlayback("stop-requested");

    private void StopPlayback(string reason)
    {
        PlaybackSession? playback;
        var pendingReleases = false;
        lock (_gate)
        {
            playback = _playback;
            if (playback is not null) playback.StopReason ??= reason;
            pendingReleases = _hasPendingOutputReleases;
            _isPaused = false;
            _resumePlayback?.TrySetResult();
            _resumePlayback = null;
        }
        try { playback?.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        if (pendingReleases)
        {
            _ = Task.Run(FlushPendingOutputReleasesAsync);
        }
        PlaybackStateChanged?.Invoke();
    }

    public void PausePlayback()
    {
        var changed = false;
        lock (_gate)
        {
            // Hold playback has no timeline to pause; only stop or trigger-up
            // can end it.
            if (!_isPlaying || _isPaused || _isHolding)
            {
                return;
            }

            _isPaused = true;
            _resumePlayback = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            changed = true;
        }
        if (changed)
        {
            PlaybackStateChanged?.Invoke();
        }
    }

    public void ResumePlayback()
    {
        var changed = false;
        lock (_gate)
        {
            changed = _isPaused;
            _isPaused = false;
            _resumePlayback?.TrySetResult();
            _resumePlayback = null;
        }
        if (changed)
        {
            PlaybackStateChanged?.Invoke();
        }
    }

    private async Task ObservePlaybackAsync(
        MacroDefinition macro,
        MacroModifierKeys triggerModifiers,
        CancellationTokenSource? holdCancellation,
        MacroInput? holdInput,
        MacroTrigger? trigger,
        bool usesDeviceLayer)
    {
        // A filter mouse's XBUTTON state can be up; poll only when it is actually down.
        var holdMonitor = holdCancellation is { } hold && holdInput is { } input &&
            MacroInputHook.SupportsPhysicalState(input) && _isPhysicallyDown(input)
                ? MonitorHoldReleaseAsync(input, hold)
                : Task.CompletedTask;
        try
        {
            await PlayAsync(
                macro,
                triggerModifiers,
                holdCancellation?.Token ?? CancellationToken.None,
                trigger,
                usesDeviceLayer).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            Error?.Invoke(exception.Message);
        }
        finally
        {
            holdCancellation?.Cancel();
            await holdMonitor.ConfigureAwait(false);
            if (holdCancellation is not null)
            {
                var removed = false;
                lock (_gate)
                {
                    foreach (var key in _suppressedInputs
                        .Where(pair => ReferenceEquals(
                            pair.Value.HoldCancellation,
                            holdCancellation))
                        .Select(pair => pair.Key)
                        .ToArray())
                    {
                        _suppressedInputs.Remove(key);
                        removed = true;
                    }
                }
                holdCancellation.Dispose();
                if (removed) RefreshHookDemand(waitForDisposal: false);
            }
        }
    }

    private async Task MonitorHoldReleaseAsync(
        MacroInput input,
        CancellationTokenSource holdCancellation)
    {
        try
        {
            while (!holdCancellation.IsCancellationRequested)
            {
                await Task.Delay(
                    HoldReleaseCheckMilliseconds,
                    holdCancellation.Token).ConfigureAwait(false);
                if (!_isPhysicallyDown(input))
                {
                    holdCancellation.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch
        {
            // A failed state probe must not leave a hold macro running forever.
            holdCancellation.Cancel();
        }
    }

    private async Task<List<MacroInput>> ExecutePlanAsync(
        MacroPlaybackPlan plan,
        PlaybackSession playback)
    {
        var cancellationToken = playback.Cancellation.Token;
        var pressed = new List<MacroInput>();
        var lastOutputIndex = -1;
        for (var index = plan.Actions.Count - 1; index >= 0; index--)
        {
            if (plan.Actions[index].Kind is not (MacroPlaybackActionKind.Delay or
                MacroPlaybackActionKind.KeyUp or MacroPlaybackActionKind.MouseButtonUp))
            {
                lastOutputIndex = index;
                break;
            }
        }
        try
        {
            for (var index = 0; index < plan.Actions.Count; index++)
            {
                var action = plan.Actions[index];
                playback.Action = action;
                playback.ActionIndex = index + 1;
                // Focus-changing actions may finish their own releases; new output stays bound.
                var releaseOnly = !plan.ContainsHeldInputs &&
                    lastOutputIndex >= 0 && index > lastOutputIndex &&
                    (action.Kind == MacroPlaybackActionKind.Delay ||
                     action.Input is { } release && pressed.Any(input => input.Matches(release)));
                await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!releaseOnly) EnsurePlaybackTarget(playback);
                if (action.DelayMilliseconds > 0)
                {
                    await DelayWithPauseAsync(
                        action.DelayMilliseconds, cancellationToken, releaseOnly ? playback : null)
                        .ConfigureAwait(false);
                }

                await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // Re-check after an action delay: the user can change focus
                // while the delay is in progress, before the input is sent.
                if (!releaseOnly) EnsurePlaybackTarget(playback);
                switch (action.Kind)
                {
                    case MacroPlaybackActionKind.KeyDown:
                    case MacroPlaybackActionKind.MouseButtonDown:
                        await SendOwnedInputAsync(action.Input!, isDown: true, playback, cancellationToken)
                            .ConfigureAwait(false);
                        if (action.Input is { } downInput)
                        {
                            pressed.RemoveAll(item => item.Matches(downInput));
                            pressed.Add(downInput);
                        }
                        break;

                    case MacroPlaybackActionKind.KeyUp:
                    case MacroPlaybackActionKind.MouseButtonUp:
                        await SendOwnedInputAsync(action.Input!, isDown: false, playback, cancellationToken)
                            .ConfigureAwait(false);
                        if (action.Input is { } upInput)
                        {
                            pressed.RemoveAll(item => item.Matches(upInput));
                        }
                        break;

                    case MacroPlaybackActionKind.MouseWheel:
                        await SendInputAsync(action.Input!, isDown: false, cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case MacroPlaybackActionKind.MouseMove:
                        await SendMousePathAsync(action, playback).ConfigureAwait(false);
                        break;

                    case MacroPlaybackActionKind.Text:
                        await _sink.SendTextAsync(action.Text ?? string.Empty, cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case MacroPlaybackActionKind.RunCommand:
                        RunCommand(action);
                        break;
                }
                playback.CompletedActions++;
            }

            // Normal completion returns what is still down. Held inputs are
            // released by PlayAsync when the trigger or the user ends them.
            return pressed;
        }
        catch
        {
            // An exception or a cancellation must never leave a key down.
            await ReleaseInputsAsync(pressed, playback).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReleaseInputsAsync(IEnumerable<MacroInput> inputs, object owner)
    {
        foreach (var input in inputs)
        {
            try
            {
                await SendOwnedInputAsync(input, isDown: false, owner, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // SendOwnedInputAsync retains failed releases for recovery before the next playback.
            }
        }
    }

    private async Task SendMousePathAsync(
        MacroPlaybackAction action,
        PlaybackSession playback)
    {
        var cancellationToken = playback.Cancellation.Token;
        var previousOffset = 0;
        foreach (var point in action.MousePath)
        {
            await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            EnsurePlaybackTarget(playback);
            var delay = point.OffsetMilliseconds - previousOffset;
            if (delay > 0)
            {
                await DelayWithPauseAsync(delay, cancellationToken).ConfigureAwait(false);
            }
            previousOffset = point.OffsetMilliseconds;
            // The delay can outlive the foreground window; do not send the
            // next mouse point into a different window.
            EnsurePlaybackTarget(playback);
            await _sink.SendMouseMoveAsync(action.MouseMoveMode, point.X, point.Y, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private Task SendInputAsync(
        MacroInput input,
        bool isDown,
        CancellationToken cancellationToken)
    {
        return _sink.SendAsync(new MacroStep
        {
            Kind = MacroStepKind.Input,
            Input = input,
            IsDown = isDown,
        }, cancellationToken);
    }

    internal async Task SendOwnedInputAsync(MacroInput input, bool isDown, object owner,
        CancellationToken cancellationToken)
    {
        await _outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var key = KeyOf(input);
            if (await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false) && !isDown)
                return;
            _outputOwners.TryGetValue(key, out var owners);
            if (isDown)
            {
                // Another owner already holds the output; adding a claim needs no OS event.
                if (owners is null || owners.Contains(owner))
                    await SendInputAsync(input, true, cancellationToken).ConfigureAwait(false);
                if (owners is null) _outputOwners[key] = owners = [];
                owners.Add(owner);
            }
            else
            {
                if (owners is not null && (!owners.Contains(owner) || owners.Count > 1))
                {
                    owners.Remove(owner);
                    return;
                }
                try
                {
                    await SendInputAsync(input, false, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    _pendingOutputReleases[key] = input.Clone();
                    _hasPendingOutputReleases = true;
                    throw;
                }
                _outputOwners.Remove(key);
            }
        }
        finally { _outputGate.Release(); }
    }

    private async Task RetryPendingOutputReleasesAsync(CancellationToken cancellationToken)
    {
        await _outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var key in _pendingOutputReleases.Keys.ToArray())
                await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false);
        }
        finally { _outputGate.Release(); }
    }

    private async Task FlushPendingOutputReleasesAsync()
    {
        await _outputGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_pendingOutputReleases.Count == 0)
            {
                return;
            }

            foreach (var key in _pendingOutputReleases.Keys.ToArray())
            {
                try
                {
                    await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false);
                }
                catch
                {
                    // Keep the entry for the ReleaseAll fallback.
                }
            }

            if (_pendingOutputReleases.Count == 0)
            {
                return;
            }
        }
        finally
        {
            _outputGate.Release();
        }

        await _outputGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_pendingOutputReleases.Count == 0)
            {
                return;
            }

            _log?.Invoke(
                $"pending release fallback keys={_pendingOutputReleases.Count}");
            try
            {
                await _sink.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
                _pendingOutputReleases.Clear();
                _outputOwners.Clear();
                _hasPendingOutputReleases = false;
            }
            catch (Exception exception)
            {
                _log?.Invoke($"release-all fallback failed: {exception.Message}");
            }
        }
        finally
        {
            _outputGate.Release();
        }
    }

    // The output gate keeps a new owner from claiming the key until recovery succeeds.
    private async Task<bool> RetryPendingOutputReleaseAsync(InputKey key)
    {
        if (!_pendingOutputReleases.TryGetValue(key, out var input)) return false;
        await SendInputAsync(input, isDown: false, CancellationToken.None).ConfigureAwait(false);
        _pendingOutputReleases.Remove(key);
        _outputOwners.Remove(key);
        _hasPendingOutputReleases = _pendingOutputReleases.Count > 0;
        return true;
    }

    private async Task<IReadOnlyList<MacroInput>> ReleaseTriggerModifiersAsync(
        MacroModifierKeys modifiers)
    {
        var released = new List<MacroInput>(4);
        if (modifiers == MacroModifierKeys.None)
        {
            return released;
        }

        // The physical modifiers were already delivered before the trigger key.
        // Record what was actually held, because GetAsyncKeyState will report
        // them as up after our synthetic releases; a later query cannot restore
        // the user's still-held physical keys.
        foreach (var input in WindowsMacroInputSink.GetPressedModifierInputs())
        {
            if ((modifiers & ModifierFlag(input.VirtualKey)) == 0)
            {
                continue;
            }

            lock (_gate)
            {
                _physicalModifierKeys.Add(input.VirtualKey);
            }

            try
            {
                await SendInputAsync(input, isDown: false, CancellationToken.None)
                    .ConfigureAwait(false);
                released.Add(input.Clone());
            }
            catch
            {
                // Best effort; playback continues even if a release is refused.
            }
        }

        return released;
    }

    private async Task RestoreTriggerModifiersAsync(IReadOnlyList<MacroInput> released)
    {
        foreach (var input in released)
        {
            // Do not re-press a modifier the user let go of during a long
            // macro. The hook tracks physical modifier events separately from
            // our synthetic releases.
            lock (_gate)
            {
                if (!_physicalModifierKeys.Contains(input.VirtualKey))
                {
                    continue;
                }
            }

            try
            {
                await SendInputAsync(input, isDown: true, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Best effort; the physical key is still held.
            }
        }
    }

    private static void RunCommand(MacroPlaybackAction action)
    {
        if (string.IsNullOrWhiteSpace(action.Command))
        {
            return;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = action.Command,
            UseShellExecute = true,
        };
        if (!string.IsNullOrWhiteSpace(action.Arguments))
        {
            startInfo.Arguments = action.Arguments;
        }
        if (!string.IsNullOrWhiteSpace(action.WorkingDirectory))
        {
            startInfo.WorkingDirectory = action.WorkingDirectory;
        }
        using var process = Process.Start(startInfo);
    }

    private async Task DelayWithPauseAsync(
        int milliseconds,
        CancellationToken cancellationToken,
        PlaybackSession? releaseTail = null)
    {
        var remaining = milliseconds;
        while (remaining > 0)
        {
            await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
            if (releaseTail?.Target is { } target && target.Window != 0 &&
                ReadPlaybackTarget() != target)
                return;
            var slice = Math.Min(remaining, 50);
            await Task.Delay(slice, cancellationToken).ConfigureAwait(false);
            remaining -= slice;
        }
    }

    private async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task? wait;
            lock (_gate)
            {
                if (!_isPaused)
                {
                    return;
                }
                wait = _resumePlayback?.Task;
            }

            if (wait is null)
            {
                return;
            }
            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void TraceSkipped(MacroDefinition macro, string reason)
    {
        if (MacroInputTrace.Enabled)
        {
            _log?.Invoke($"trigger skipped macro={macro.Name} id={macro.Id} reason={reason}");
        }
    }

    private static MacroInput? NormalizePlaybackShortcut(MacroInput? input) =>
        input is not null &&
        !input.IsModifierKey &&
        input.IsValid(allowPrimaryMouseButton: false, allowWheel: false)
            ? input.Clone()
            : null;

    private MacroPlaybackTarget ReadPlaybackTarget()
    {
        if (PlaybackTargetProvider is { } provider)
        {
            return provider();
        }

        var window = GetForegroundWindow();
        _ = GetWindowThreadProcessId(window, out var processId);
        return new MacroPlaybackTarget(window, processId);
    }

    private void EnsurePlaybackTarget(PlaybackSession playback)
    {
        playback.Cancellation.Token.ThrowIfCancellationRequested();
        if (playback.Target is not { } target || target.Window == 0)
        {
            return;
        }

        var current = ReadPlaybackTarget();
        if (current.Window != target.Window ||
            current.ProcessId != target.ProcessId)
        {
            // Cancel this owner; its finally releases inputs and retries failed key-ups.
            lock (_gate)
            {
                playback.StopReason ??= "foreground-window-changed";
            }
            playback.Cancellation.Cancel();
            _log?.Invoke(
                $"playback target changed expected=0x{target.Window:X}/{target.ProcessId} " +
                $"current=0x{current.Window:X}/{current.ProcessId}");
            throw new InvalidOperationException(
                "Playback stopped because the foreground window changed.");
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint processId);
}
