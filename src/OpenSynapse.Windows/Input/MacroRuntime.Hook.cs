using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal sealed partial class MacroRuntime
{
    internal Task<Task?> GetPrivateKeyReaderCompletionAsync(
        ushort productId, string instanceId, CancellationToken cancellationToken)
    {
        MacroInputHook? hook;
        lock (_gate) hook = _disposed ? null : _hook;
        return hook?.GetPrivateKeyReaderCompletionAsync(productId, instanceId, cancellationToken)
            ?? Task.FromResult<Task?>(null);
    }

    /// <summary>
    /// Stops any active playback and closes the private HID readers as soon as
    /// Windows locks or the user becomes idle. A playing macro can keep injecting
    /// input and reset the OS idle timer, so the hook must be suspended too.
    /// </summary>
    internal void SetDeviceIoPaused(bool paused)
    {
        Volatile.Write(ref _deviceIoPaused, paused ? 1 : 0);
        MacroInputHook? hook;
        MacroInputHook? disposedHook = null;
        List<CancellationTokenSource> heldCancellations = [];
        lock (_gate)
        {
            hook = _disposed ? null : _hook;
            if (paused)
            {
                _inputGeneration++;
                BeginOutputDrainLocked();
                // A private HID read can stay pending at the kernel even after
                // its managed stream is disposed. Tear the whole hook down so
                // the receiver handle is closed before the display idle timer
                // is allowed to run, then rebuild it on resume.
                if (hook is not null)
                {
                    _hook = null;
                    hook.CaptureMouseMoves = false;
                    disposedHook = hook;
                    hook = null;
                }
                foreach (var suppressed in _suppressedInputs.Values)
                {
                    if (suppressed.HoldCancellation is { } hold)
                    {
                        heldCancellations.Add(hold);
                    }
                }
                _suppressedInputs.Clear();
                _pendingProfileKeys.Clear();
                _physicalModifierKeys.Clear();
                _suppressedCapture = null;
                _recordingStopInput = null;
                _hyperShiftHeld = false;
            }
        }
        if (paused)
        {
            foreach (var hold in heldCancellations)
            {
                try { hold.Cancel(); } catch (ObjectDisposedException) { }
            }
            StopAllTurbo();
            StopPlayback("system-idle");
            DisposeHook(disposedHook);
            if (disposedHook is not null)
                _log?.Invoke("device I/O paused: input hook and private HID readers disposed");
        }
        else
        {
            var rearmed = false;
            lock (_gate)
            {
                if (!_disposed && _installInputHooks && _hook is null && !CanDetachHookLocked())
                    EnsureHookLocked();
                rearmed = _hook is not null;
            }
            if (rearmed)
                _log?.Invoke("device I/O resumed: input hook re-armed");
        }
    }

    private bool EnsureHookLocked()
    {
        if (!_installInputHooks) return !_disposed;
        if (_disposed)
        {
            return false;
        }
        // Device I/O pause owns the lifecycle: a hook must not reopen private
        // HID readers while the screen is idle or the session is locked.
        if (Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return true;
        }

        MacroInputHook? created = null;
        try
        {
            var demand = GetLowLevelHookDemandLocked();
            if (_hook is not null)
            {
                _hook.SetLowLevelHooks(demand);
                return true;
            }
            var hook = created = new MacroInputHook(HandleInput, _log);
            hook.IsPlaybackActive = () => _isPlaying;
            hook.Activity = () => Activity?.Invoke();
            hook.WirelessConnectionChanged = () => WirelessConnectionChanged?.Invoke();
            hook.SuspendRazerReaders = _suspendRazerReaders;
            hook.Failure = message =>
            {
                var failed = Volatile.Read(ref _playback);
                _ = Task.Run(() =>
                {
                    lock (_gate)
                    {
                        if (!ReferenceEquals(_hook, hook)) return;
                        if (failed is not null) failed.StopReason ??= "input-hook-failed";
                    }
                    try { failed?.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
                    Error?.Invoke(message);
                });
            };
            hook.SetLowLevelHooks(demand);
            hook.Start();
            _hook = hook;
            hook.NotifyDeviceIoPaused(Volatile.Read(ref _deviceIoPaused) != 0);
            return true;
        }
        catch (Exception exception)
        {
            if (created is not null) _ = Task.Run(created.Dispose);
            Error?.Invoke(exception.Message);
            return false;
        }
    }

    private MacroInputHook? DetachHookLocked()
    {
        var hook = _hook;
        _hook = null;
        if (hook is not null)
        {
            hook.CaptureMouseMoves = false;
        }
        _suppressedCapture = null;
        foreach (var suppressed in _suppressedInputs.Values)
        {
            suppressed.HoldCancellation?.Cancel();
        }
        _suppressedInputs.Clear();
        _pendingProfileKeys.Clear();
        return hook;
    }

    /// <summary>
    /// Rebuilds the input hook after a suspend: a pending HID read can outlive the
    /// sleep and never deliver another report, which silently stops every
    /// device-scoped trigger until the app restarts.
    /// </summary>
    internal void RestartInputHook()
    {
        MacroInputHook? hook;
        lock (_gate)
        {
            hook = DetachHookLocked();
            // Nothing to restart when no macro needed the hook in the first place.
            if (hook is not null && Volatile.Read(ref _deviceIoPaused) == 0)
            {
                EnsureHookLocked();
            }
        }

        DisposeHook(hook);
    }

    // Outside _gate: Dispose joins a hook thread that may be waiting for that lock.
    private static void DisposeHook(MacroInputHook? hook) => hook?.Dispose();

    private void RefreshHookDemand(bool waitForDisposal = true)
    {
        MacroInputHook? detached = null;
        lock (_gate)
        {
            if (_disposed) return;
            if (CanDetachHookLocked()) detached = DetachHookLocked();
            else EnsureHookLocked();
        }
        if (detached is null) return;
        if (waitForDisposal) DisposeHook(detached);
        else _ = Task.Run(() => DisposeHook(detached));
    }

    private Task WaitForHookReadyAsync(CancellationToken cancellationToken = default)
    {
        MacroInputHook? hook;
        lock (_gate) hook = _hook;
        return hook?.WaitForLowLevelHooksAsync(cancellationToken) ?? Task.CompletedTask;
    }

    private void KeepSuppressedReleaseLocked(MacroInput? input)
    {
        if (input is not null)
            _suppressedInputs[KeyOf(input)] = new SuppressedInput(MacroTriggerMode.Press, null);
    }

    private MacroLowLevelHooks GetLowLevelHookDemandLocked()
    {
        if (_recording is not null || _recordingPending ||
            _triggerCapture is not null || _stepCapture is not null)
            return MacroLowLevelHooks.Keyboard | MacroLowLevelHooks.Mouse;

        var demand = _isPlaying ? MacroLowLevelHooks.Keyboard : MacroLowLevelHooks.None;
        demand |= HooksForInput(_playbackStartShortcut);
        if (_isPlaying || _playbackCountdown is not null)
            demand |= HooksForInput(_playbackStopShortcut);
        demand |= HooksForInput(_recordingStopInput) | HooksForInput(_suppressedCapture);
        foreach (var key in _suppressedInputs.Keys)
            demand |= HooksForInputKind(key.Kind, key.Code);
        foreach (var macro in _macros)
        {
            if (!macro.Enabled || !CanRunMacro(macro)) continue;
            foreach (var trigger in macro.AllTriggers)
            {
                if (DeviceBinding(macro, trigger) is { } owner &&
                    Devices.RazerMouseHostMappingSession.RequiresTiltHost(owner.ProductId, trigger.Input)) continue;
                // Even an unmodified private trigger must distinguish Ctrl+button from button.
                demand |= MacroLowLevelHooks.Keyboard | HooksForInput(trigger.Input);
            }
        }
        return demand;
    }

    private static MacroLowLevelHooks HooksForInput(MacroInput? input) => input is null
        ? MacroLowLevelHooks.None : HooksForInputKind(input.Kind, input.MouseButton);

    private static MacroLowLevelHooks HooksForInputKind(MacroInputKind kind, int mouseButton) => kind switch
    {
        MacroInputKind.Keyboard => MacroLowLevelHooks.Keyboard,
        MacroInputKind.MouseButton when mouseButton is >= 1 and <= 5 => MacroLowLevelHooks.Mouse,
        MacroInputKind.MouseWheel when mouseButton is not (0x34 or 0x35) => MacroLowLevelHooks.Mouse,
        _ => MacroLowLevelHooks.None,
    };

    private bool CanDetachHookLocked() =>
        _unhandledRazerKeyHandler is null &&
        _accessoryButtonInputHandler is null &&
        _recording is null &&
        !_recordingPending &&
        _triggerCapture is null &&
        _stepCapture is null &&
        !_isPlaying &&
        _playbackCountdown is null &&
        _playbackStartShortcut is null &&
        _recordingStopInput is null && _suppressedCapture is null &&
        _suppressedInputs.Count == 0 &&
        !HasTrigger(_macros);
}
