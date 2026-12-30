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
    private Task _systemShortcutPlaybackTail = Task.CompletedTask;
    private long _systemShortcutPlaybackGeneration;

    private sealed class PlaybackSession(CancellationTokenSource cancellation)
    {
        internal CancellationTokenSource Cancellation { get; } = cancellation;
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
        bool usesDeviceLayer = false,
        IReadOnlyDictionary<string, MacroDefinition>? macroMapOverride = null,
        CancellationToken pressRelease = default)
    {
        ArgumentNullException.ThrowIfNull(macro);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _deviceIoPaused) != 0) return;
        if (SoftwareShortcutCatalog.ActionOf(macro.Id) is null)
        {
            await PlayCoreAsync(
                macro, triggerModifiers, cancellationToken, trigger, usesDeviceLayer,
                shortcutGeneration: null, macroMapOverride, pressRelease).ConfigureAwait(false);
            return;
        }

        Task previous;
        TaskCompletionSource queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _systemShortcutPlaybackTail;
            _systemShortcutPlaybackTail = queued.Task;
            generation = _systemShortcutPlaybackGeneration;
        }

        try
        {
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
            await PlayCoreAsync(
                macro, triggerModifiers, cancellationToken, trigger, usesDeviceLayer,
                generation, macroMapOverride, pressRelease).ConfigureAwait(false);
        }
        finally
        {
            queued.TrySetResult();
        }
    }

    private async Task PlayCoreAsync(
        MacroDefinition macro,
        MacroModifierKeys triggerModifiers,
        CancellationToken cancellationToken,
        MacroTrigger? trigger,
        bool usesDeviceLayer,
        long? shortcutGeneration,
        IReadOnlyDictionary<string, MacroDefinition>? macroMapOverride,
        CancellationToken pressRelease)
    {
        ArgumentNullException.ThrowIfNull(macro);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return;
        }
        if (ProfileSwitchActionCatalog.TryParse(macro.Id, out var profileRequest))
        {
            Task request;
            lock (_gate) request = QueueProfileSwitchLocked(profileRequest, cancellationToken);
            await request.ConfigureAwait(false);
            return;
        }
        var playbackMode = macro.EffectivePlaybackMode(trigger);
        var repeatUntilStopped = playbackMode == MacroPlaybackMode.RepeatUntilStopped;
        IReadOnlyDictionary<string, MacroDefinition> macroMap;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            macroMap = macroMapOverride ?? _macroMap;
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

        // Only unpaired downs follow Press-up. Taps and explicitly balanced chords run to completion.
        if (!plan.ContainsHeldInputs) pressRelease = default;
        PlaybackSession playback;
        Task previous;
        bool hookStarted;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            pressRelease.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _deviceIoPaused) != 0)
            {
                return;
            }
            if (_recording is not null || _recordingPending)
            {
                throw new InvalidOperationException(
                    "A macro recording is in progress; playback cannot start.");
            }

            if (shortcutGeneration is long expectedGeneration)
            {
                if (expectedGeneration != _systemShortcutPlaybackGeneration)
                {
                    return;
                }
            }
            else
            {
                // A regular macro keeps the existing replace behavior and invalidates
                // system shortcuts that were queued behind the previous playback.
                _systemShortcutPlaybackGeneration++;
            }

            // A device trigger supersedes an editor preview that has not started yet.
            _playbackCountdown?.Cancel();
            if (_playback is { } replaced)
            {
                replaced.StopReason ??= "replaced";
                replaced.Cancellation.Cancel();
            }
            previous = _playbackCompletion;
            playback = new PlaybackSession(
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, pressRelease));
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
            if (Volatile.Read(ref _deviceIoPaused) != 0)
            {
                playback.Cancellation.Cancel();
                throw new OperationCanceledException(
                    "Device input is paused.", playback.Cancellation.Token);
            }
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
            // Macros are global; the foreground snapshot is diagnostic, not a window binding.
            var foreground = ReadPlaybackTarget();
            _log?.Invoke(
                $"playback started id={macro.Id} actions={plan.Actions.Count} " +
                $"kinds={string.Join(",", plan.Actions.Select(action => action.Kind).Distinct())} " +
                $"window=0x{foreground.Window:X} process={foreground.ProcessId}");

            PlaybackStateChanged?.Invoke();
            PlaybackStarted?.Invoke(macro, trigger?.Mode, playbackMode);
            releasedModifiers = await ReleaseTriggerModifiersAsync(triggerModifiers).ConfigureAwait(false);
            do
            {
                playback.Cancellation.Token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _deviceIoPaused) != 0)
                {
                    playback.Cancellation.Cancel();
                    throw new OperationCanceledException(
                        "Device input is paused.", playback.Cancellation.Token);
                }
                heldInputs = await ExecutePlanAsync(plan, playback).ConfigureAwait(false);
                if (heldInputs.Count > 0 || !repeatUntilStopped)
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
                // Keep ownership until the trigger releases or playback stops.
                playback.Cancellation.Token.ThrowIfCancellationRequested();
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
                var repeatable = heldInputs
                    .Where(static input =>
                        input.Kind == MacroInputKind.Keyboard && !input.IsModifierKey)
                    .ToArray();
                var needsRepeat = repeatable.Length > 0 &&
                    _sink is not RazerFilterMacroInputSink { NativeKeyboardRepeatActive: true };
                if (!needsRepeat)
                {
                    while (true)
                    {
                        await Task.Delay(HoldReleaseCheckMilliseconds, playback.Cancellation.Token)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    // SendInput keeps the key state down but never auto-repeats; replay
                    // key-downs at the user's Windows repeat cadence until stop.
                    await Task.Delay(
                        Math.Max(1, KeyboardRepeatDelayMilliseconds),
                        playback.Cancellation.Token).ConfigureAwait(false);
                    var repeatInterval = Math.Max(1, KeyboardRepeatIntervalMilliseconds);
                    while (true)
                    {
                        if (_sink is RazerFilterMacroInputSink { NativeKeyboardRepeatActive: true })
                        {
                            while (true)
                            {
                                await Task.Delay(
                                    HoldReleaseCheckMilliseconds,
                                    playback.Cancellation.Token).ConfigureAwait(false);
                            }
                        }
                        playback.Cancellation.Token.ThrowIfCancellationRequested();
                        foreach (var input in repeatable)
                        {
                            await SendInputAsync(input, isDown: true, playback.Cancellation.Token)
                                .ConfigureAwait(false);
                        }
                        await Task.Delay(repeatInterval, playback.Cancellation.Token)
                            .ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (playback.Cancellation.IsCancellationRequested)
        {
            var released = pressRelease.IsCancellationRequested ||
                trigger?.Mode is MacroTriggerMode.Hold or MacroTriggerMode.HoldRepeat;
            result = playback.StopReason ?? (released ? "trigger-released" : "cancelled");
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
            _systemShortcutPlaybackGeneration++;
            _playbackCountdown?.Cancel();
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
        bool usesDeviceLayer,
        IReadOnlyDictionary<string, MacroDefinition>? macroMapOverride)
    {
        var holdMonitor = holdCancellation is { IsCancellationRequested: false } hold &&
            holdInput is { } input && MacroInputHook.SupportsPhysicalState(input)
                ? MonitorHoldReleaseAsync(input, hold)
                : Task.CompletedTask;
        try
        {
            var release = holdCancellation?.Token ?? CancellationToken.None;
            var press = trigger?.Mode == MacroTriggerMode.Press;
            await PlayAsync(macro, triggerModifiers, press ? default : release, trigger,
                usesDeviceLayer, macroMapOverride, pressRelease: press ? release : default).ConfigureAwait(false);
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
            if (holdCancellation is not null && holdInput is not null)
            {
                var released = holdCancellation.IsCancellationRequested;
                holdCancellation.Cancel();
                await holdMonitor.ConfigureAwait(false);
                var key = KeyOf(holdInput);
                var removed = false;
                lock (_gate)
                {
                    if (_suppressedInputs.TryGetValue(key, out var pending) &&
                        ReferenceEquals(pending.HoldCancellation, holdCancellation))
                    {
                        // Completion or profile stop is not a physical up. Keep swallowing repeats.
                        if (released) removed = _suppressedInputs.Remove(key);
                        else _suppressedInputs[key] = pending with { HoldCancellation = null };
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
            // A filter mouse's XBUTTON state can be up; poll only when it is actually down.
            if (!_isPhysicallyDown(input)) return;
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
        try
        {
            for (var index = 0; index < plan.Actions.Count; index++)
            {
                var action = plan.Actions[index];
                playback.Action = action;
                playback.ActionIndex = index + 1;
                await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (action.DelayMilliseconds > 0)
                {
                    await DelayWithPauseAsync(action.DelayMilliseconds, cancellationToken)
                        .ConfigureAwait(false);
                }

                await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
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
            var delay = point.OffsetMilliseconds - previousOffset;
            if (delay > 0)
            {
                await DelayWithPauseAsync(delay, cancellationToken).ConfigureAwait(false);
            }
            previousOffset = point.OffsetMilliseconds;
            cancellationToken.ThrowIfCancellationRequested();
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
        CancellationToken cancellationToken)
    {
        var remaining = milliseconds;
        while (remaining > 0)
        {
            await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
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

    private static int ReadKeyboardRepeatDelayMilliseconds()
    {
        uint delayIndex = 1;
        return SystemParametersInfo(SpiGetKeyboardDelay, 0, ref delayIndex, 0)
            ? 250 + (int)Math.Min(delayIndex, 3u) * 250
            : 500;
    }

    private static int ReadKeyboardRepeatIntervalMilliseconds()
    {
        uint speed = 31;
        if (!SystemParametersInfo(SpiGetKeyboardSpeed, 0, ref speed, 0))
        {
            return 34;
        }
        speed = Math.Min(speed, 31u);
        var charsPerSecond = 2.5 + speed * 27.5 / 31.0;
        return Math.Clamp((int)Math.Ceiling(1000.0 / charsPerSecond), 20, 400);
    }

    private const uint SpiGetKeyboardSpeed = 0x000A;
    private const uint SpiGetKeyboardDelay = 0x0016;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(
        uint action, uint parameter, ref uint value, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint processId);
}
