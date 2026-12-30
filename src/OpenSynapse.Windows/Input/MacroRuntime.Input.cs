using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Input;

internal sealed partial class MacroRuntime
{
    /// <summary>
    /// A press that arrives this long after an unreleased down cannot be an
    /// auto-repeat; it is the release the device never sent. Keeping the
    /// suppression entry would swallow every later press until the app restarts.
    /// </summary>
    internal long StaleSuppressedInputMilliseconds { get; set; } = 10_000;

    public void SetHyperShiftHeld(bool held)
    {
        if (held && Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return;
        }
        var stopPlayback = false;
        lock (_gate)
        {
            if (_hyperShiftHeld == held)
            {
                return;
            }

            _hyperShiftHeld = held;
            if (_isPlaying &&
                !_activePlaybackUsesDeviceLayer &&
                _activePlaybackMacroId is { } activeId &&
                _macroMap.TryGetValue(activeId, out var active) &&
                active.AllTriggers.Any() &&
                !active.AllTriggers.Any(trigger => trigger.HyperShiftLayer == held))
            {
                stopPlayback = true;
            }
        }

        if (stopPlayback)
        {
            StopPlayback("layer-changed");
        }
    }

    private static bool IsAnalogKey(MacroInput input) =>
        input is { Kind: MacroInputKind.Keyboard, DeviceId: RazerAnalogHostOptions.ProductId };

    private static bool IsDeviceInput(MacroInput input) => IsAnalogKey(input) || input.Kind is
        MacroInputKind.RazerKey or MacroInputKind.DeviceButton or MacroInputKind.NagaSideButton or
        MacroInputKind.MouseButton or MacroInputKind.MouseWheel;

    internal bool HandleDeviceInput(MacroInput input, bool isDown, bool hyperShiftLayer)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!IsDeviceInput(input) ||
            input.Kind == MacroInputKind.MouseButton && input.MouseButton is not (>= 1 and <= 5) ||
            string.IsNullOrWhiteSpace(input.InstanceId) ||
            !input.IsValid(allowPrimaryMouseButton: true, allowNagaSideButton: true, allowDeviceButton: true))
        {
            throw new ArgumentException("A device mapping input requires a valid button and device instance.", nameof(input));
        }

        // Only the filter's physical tilt switches have a real up edge.
        if (IsWheelPulse(input) && !isDown) return false;

        var value = new MacroInputEvent(input, isDown, Environment.TickCount64) { HyperShiftLayer = hyperShiftLayer };
        if (IsAnalogKey(input))
        {
            if (input.IsModifierKey) { TrackPhysicalModifier(value); return false; }
            var modifiers = WindowsMacroInputSink.GetModifierState();
            lock (_gate)
                foreach (var key in _physicalModifierKeys) modifiers |= ModifierFlag(key);
            value = value with { Modifiers = modifiers };
        }
        return HandleInput(value);
    }

    private static bool IsWheelPulse(MacroInput input) => input.Kind == MacroInputKind.MouseWheel &&
        input is not { WheelHorizontal: true, MouseButton: 0x34 or 0x35 };

    private bool HandleInput(MacroInputEvent value)
    {
        var refreshHooks = false;
        try { return HandleInputCore(value, ref refreshHooks); }
        finally
        {
            if (refreshHooks) RefreshHookDemand(waitForDisposal: false);
        }
    }

    private bool HandleInputCore(MacroInputEvent value, ref bool refreshHooks)
    {
        // While the session is locked or the user is idle, neither physical
        // triggers nor reports replayed by a device runtime may start output.
        // Releases are already flushed by SetDeviceIoPaused; allowing them back
        // into the trigger matcher would recreate stale suppressed entries.
        if (Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return false;
        }
        // Raw Input and the filter see the same side key; only its owning instance is deduplicated.
        if (value.HyperShiftLayer is null && value.Input.Kind == MacroInputKind.NagaSideButton &&
            IsMouseHostInputOwned?.Invoke(value.Input) == true) return false;
        var wheelPulse = IsWheelPulse(value.Input);
        if (value.IsCancellation)
        {
            lock (_gate) _pendingProfileKeys.Remove(KeyOf(value.Input));
        }
        TrackPhysicalModifier(value);
        if (value.IsMouseMove)
        {
            MacroRecordingSession? mouseRecording;
            bool recordOwnWindow;
            lock (_gate)
            {
                mouseRecording = _recording;
                recordOwnWindow = _recordingOptions.RecordOwnWindow;
            }
            if (mouseRecording is not null &&
                (recordOwnWindow || _isOwnWindowForeground?.Invoke() != true))
            {
                mouseRecording.TryAddMouseMove(
                    value.X,
                    value.Y,
                    value.TimestampMilliseconds,
                    value.WindowLeft,
                    value.WindowTop,
                    value.WindowWidth,
                    value.WindowHeight);
            }
            return false;
        }

        if (value.HyperShiftLayer is null && value.Input.Kind == MacroInputKind.RazerKey &&
            MousePrivateInputHandler?.Invoke(value.Input, value.IsDown) == true) return true;
        if (value.Input.Kind == MacroInputKind.RazerKey &&
            _accessoryButtonInputHandler?.Invoke(value.Input, value.IsDown, value.IsCancellation) == true)
        {
            return true;
        }

        // A profile reload may change shortcuts and triggers before this key comes back up.
        if (TryHandleProfileSwitchInput(value))
        {
            refreshHooks = true;
            return true;
        }

        if (MacroInputTrace.Enabled)
        {
            _log?.Invoke(
                $"input {MacroInputFormatter.Describe(value.Input)} down={value.IsDown} " +
                $"modifiers={value.Modifiers} hyperShift={value.HyperShiftLayer ?? _hyperShiftHeld}");
        }

        // A Razer private key only exists on the device's own report stream; the
        // once-per-collection reader log cannot tell "the key never arrived" from
        // "the trigger stopped matching". Never write the log on the hook thread.
        if (value.IsDown && value.Input.Kind == MacroInputKind.RazerKey)
        {
            var message =
                $"razer-key down code=0x{value.Input.RazerKeyCode:X2} " +
                $"device=0x{value.Input.DeviceId:X4}";
            _ = Task.Run(() => _log?.Invoke(message));
        }

        if (value.HyperShiftLayer is null &&
            value.Input.Kind == MacroInputKind.RazerKey &&
            value.Input.DeviceId is > 0 and <= 0xFFFF &&
            RazerPrivateKeyCatalog.CanObserveHyperShift((ushort)value.Input.DeviceId) &&
            RazerPrivateKeyCatalog.IsHyperShift(
                (ushort)value.Input.DeviceId,
                value.Input.RazerKeyCode))
        {
            SetHyperShiftHeld(value.IsDown);
        }

        // An unclaimed private-key release returns from the macro lock below;
        // stop its turbo here so hold-to-turbo ends with the physical key.
        if (value.Input.Kind == MacroInputKind.RazerKey &&
            value.Input.DeviceId is > 0 and <= 0xFFFF &&
            !value.IsDown)
        {
            StopTurbo(value.Input);
        }

        MacroDefinition? playMacro = null;
        Task? profileSwitch = null;
        var playModifiers = MacroModifierKeys.None;
        MacroTrigger? playTrigger = null;
        var suppress = false;
        var stopRequested = false;
        var stopPlayback = false;
        var startPlayback = false;
        CancellationTokenSource? holdCancellation = null;
        MacroInput? holdInput = null;
        MacroInput? unhandledRazerKey = null;
        var unhandledHyperShift = value.HyperShiftLayer ?? _hyperShiftHeld;

        var key = KeyOf(value.Input);
        lock (_gate)
        {
            if (_disposed) return false;
            var canUsePlaybackShortcuts =
                _recording is null &&
                _stepCapture is null &&
                _triggerCapture is null &&
                !_recordingPending;
            stopPlayback = canUsePlaybackShortcuts && value.IsDown && (_isPlaying || _playbackCountdown is not null) &&
                _playbackStopShortcut.Matches(value.Input);
            // Pair shortcuts by input and instance, even across a profile or recording change.
            if ((!value.IsDown || !canUsePlaybackShortcuts || stopPlayback || _playbackStartShortcut?.Matches(value.Input) == true) &&
                TryConsumeSuppressedInputLocked(key, value, ref refreshHooks))
                return true;

            if (stopPlayback)
                _suppressedInputs[key] = new SuppressedInput(MacroTriggerMode.Press, null);
        }

        if (stopPlayback)
        {
            StopPlayback("stop-shortcut");
            return true;
        }

        IReadOnlyList<MacroDefinition>? scopedMacros = null;
        IReadOnlyDictionary<string, MacroDefinition>? scopedMacroMap = null;
        if (value.IsDown && !string.IsNullOrWhiteSpace(value.Input.InstanceId) && IsDeviceInput(value.Input) &&
            DeviceMacroResolver is { } deviceMacroResolver)
        {
            scopedMacros = deviceMacroResolver(value.Input);
            if (scopedMacros is not null)
            {
                var map = new Dictionary<string, MacroDefinition>(StringComparer.Ordinal);
                foreach (var macro in scopedMacros)
                    map.TryAdd(macro.Id, macro);
                scopedMacroMap = map;
            }
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (_recording is not null || _stepCapture is not null ||
                _triggerCapture is not null || _recordingPending)
                _pendingProfileKeys.Clear();

            if (_recordingStopInput is { } heldStop &&
                heldStop.Matches(value.Input))
            {
                if (!value.IsDown)
                {
                    _recordingStopInput = null;
                    refreshHooks = true;
                }
                return true;
            }

            if (_recording is { } recording)
            {
                if (_recordingOptions.StopShortcut is { } stopShortcut &&
                    stopShortcut.Matches(value.Input))
                {
                    _recordingStopInput = value.IsDown ? value.Input.Clone() : null;
                    if (value.IsDown)
                    {
                        stopRequested = true;
                    }
                    suppress = true;
                    goto InputHandled;
                }

                // Do not record input in our own editor unless the user opted in.
                if (!_recordingOptions.RecordOwnWindow &&
                    _isOwnWindowForeground?.Invoke() == true)
                {
                    return false;
                }

                // Record the standard hook key, not unreplayable device-scoped triggers.
                if (value.Input.Kind is MacroInputKind.NagaSideButton or
                    MacroInputKind.DeviceButton or MacroInputKind.RazerKey ||
                    value.Input.Kind == MacroInputKind.MouseButton &&
                    value.Input.MouseButton > 5)
                {
                    return false;
                }

                if (value.IsDown || wheelPulse || value.Input.Kind != MacroInputKind.MouseWheel)
                    recording.TryAdd(StepInput(value.Input), value.IsDown, value.TimestampMilliseconds);
                return false;
            }

            if (_stepCapture is { } stepCapture)
            {
                if (value.Input.Kind == MacroInputKind.MouseButton &&
                    value.Input.MouseButton is 1 or 2 &&
                    _isOwnWindowForeground?.Invoke() == true)
                {
                    return false;
                }

                if ((!value.IsDown && !wheelPulse) ||
                    !value.Input.IsValid(allowPrimaryMouseButton: true, allowWheel: true))
                {
                    return false;
                }

                _stepCapture = null;
                refreshHooks = true;
                if (!wheelPulse)
                {
                    _suppressedCapture = value.Input.Clone();
                }
                stepCapture.TrySetResult(StepInput(value.Input).Clone());
                return true;
            }

            if (_triggerCapture is { } capture)
            {
                if (value.HyperShiftLayer is null &&
                    value.Input.Kind == MacroInputKind.RazerKey &&
                    value.Input.DeviceId is > 0 and <= 0xFFFF &&
                    RazerPrivateKeyCatalog.IsHyperShift(
                        (ushort)value.Input.DeviceId,
                        value.Input.RazerKeyCode))
                {
                    return false;
                }

                if (!value.IsDown ||
                    !value.Input.IsValid(
                        allowPrimaryMouseButton: false,
                        allowWheel: false,
                        allowNagaSideButton: _triggerCaptureAllowsNagaSideButton,
                        allowDeviceButton: _triggerCaptureAllowsDeviceButton,
                        allowExtraMouseButton: true))
                {
                    return false;
                }

                if (value.Input.IsModifierKey)
                {
                    return false;
                }

                var modifiers = _triggerCaptureAllowsModifiers
                    ? value.Modifiers
                    : MacroModifierKeys.None;
                _triggerCapture = null;
                refreshHooks = true;
                _suppressedCapture = value.Input.Clone();
                capture.TrySetResult(new MacroTrigger
                {
                    Input = value.Input.Clone(),
                    Modifiers = modifiers,
                    HyperShiftLayer = value.HyperShiftLayer ?? _hyperShiftHeld,
                });
                return true;
            }

            if (_recordingPending)
            {
                return false;
            }

            if (_suppressedCapture is { } captureSuppressed &&
                captureSuppressed.Matches(value.Input))
            {
                if (!value.IsDown)
                {
                    _suppressedCapture = null;
                    refreshHooks = true;
                }
                return true;
            }

            // Recover a missing release under the same lock as the new trigger match.
            if (TryConsumeSuppressedInputLocked(key, value, ref refreshHooks, matchingTrigger: true)) return true;

            if (!value.IsDown && !wheelPulse)
            {
                if (_pendingProfileKeys.Remove(key, out var layer))
                {
                    unhandledRazerKey = value.Input.Clone();
                    unhandledHyperShift = layer;
                    goto InputHandled;
                }
                return false;
            }

            if (FindTrigger(scopedMacros ?? _macros, value) is { } match)
            {
                var (macro, trigger) = match;
                if (MacroInputTrace.Enabled)
                {
                    _log?.Invoke(
                        $"trigger matched macro={macro.Name} id={macro.Id} mode={trigger.Mode}");
                }
                suppress = true;
                _pendingProfileKeys.Remove(key);
                playModifiers = trigger.Modifiers;
                if (ProfileSwitchActionCatalog.TryParse(macro.Id, out var profileRequest))
                {
                    if (!wheelPulse)
                        _suppressedInputs[key] = new SuppressedInput(MacroTriggerMode.Press, macro.Id);
                    profileSwitch = QueueProfileSwitchLocked(profileRequest, CancellationToken.None);
                    goto InputHandled;
                }
                if (!wheelPulse)
                {
                    _suppressedInputs[key] = new SuppressedInput(
                        trigger.Mode, macro.Id, DownTick: Environment.TickCount64);
                }

                switch (trigger.Mode)
                {
                    case MacroTriggerMode.Hold:
                    case MacroTriggerMode.HoldRepeat:
                        if (wheelPulse)
                        {
                            playMacro = macro;
                            playTrigger = AsWheelPress(macro, trigger);
                        }
                        else if (!_isPlaying ||
                            !StringComparer.Ordinal.Equals(_activePlaybackMacroId, macro.Id))
                        {
                            playMacro = macro;
                            playTrigger = trigger;
                        }
                        break;

                    case MacroTriggerMode.Toggle:
                        if (_isPlaying &&
                            StringComparer.Ordinal.Equals(_activePlaybackMacroId, macro.Id))
                        {
                            stopPlayback = true;
                        }
                        else
                        {
                            playMacro = macro;
                            playTrigger = trigger;
                        }
                        break;

                    case MacroTriggerMode.Sequence:
                        if (macro.Steps.Count > 0)
                        {
                            var index = _sequencePositions.GetValueOrDefault(macro.Id) %
                                macro.Steps.Count;
                            _sequencePositions[macro.Id] = (index + 1) % macro.Steps.Count;
                            playMacro = new MacroDefinition
                            {
                                Id = macro.Id,
                                Name = macro.Name,
                                PlaybackMode = MacroPlaybackMode.Once,
                                PlaybackSpeed = macro.PlaybackSpeed,
                                MouseTrackingMode = macro.MouseTrackingMode,
                                Steps = [macro.Steps[index]],
                            };
                        }
                        break;

                    default:
                        playMacro = macro;
                        playTrigger = trigger;
                        break;
                }

                if (playMacro is not null &&
                    !wheelPulse &&
                    (trigger.Mode is MacroTriggerMode.Hold or MacroTriggerMode.HoldRepeat ||
                     trigger.Mode == MacroTriggerMode.Press &&
                     macro.EffectivePlaybackMode(trigger) == MacroPlaybackMode.Once))
                {
                    holdCancellation = new CancellationTokenSource();
                    holdInput = value.Input.Clone();
                    _suppressedInputs[key] = _suppressedInputs[key] with
                    {
                        HoldCancellation = holdCancellation,
                    };
                }
            }
            else if (value.IsDown && _playbackStartShortcut?.Matches(value.Input) == true)
            {
                // Existing profiles and device-specific rules can overlap the global play shortcut.
                // An explicit binding plays its own macro, never the editor selection.
                _suppressedInputs[key] = new SuppressedInput(MacroTriggerMode.Press, null);
                startPlayback = !_isPlaying;
                suppress = true;
            }

            if (!suppress &&
                value.HyperShiftLayer is null &&
                value.IsDown &&
                value.Input.Kind == MacroInputKind.RazerKey &&
                _recording is null &&
                _stepCapture is null &&
                _triggerCapture is null &&
                !_recordingPending)
            {
                if (value.Input.DeviceId is > 0 and <= ushort.MaxValue &&
                    RazerPrivateKeyCatalog.IsProfileSwitch((ushort)value.Input.DeviceId, value.Input.RazerKeyCode))
                {
                    // Synapse navigates profiles on release; held/repeated reports count as one press.
                    _pendingProfileKeys.TryAdd(key, unhandledHyperShift);
                }
                else
                {
                    unhandledRazerKey = value.Input.Clone();
                }
            }
        }

        if (value.Input.Kind == MacroInputKind.RazerKey &&
            value.Input.DeviceId is > 0 and <= 0xFFFF)
        {
            if (value.IsDown)
            {
                if (!suppress &&
                    playMacro is null &&
                    TurboResolver?.Invoke(value.Input, value.HyperShiftLayer ?? _hyperShiftHeld) is { } turbo)
                {
                    StartTurbo(value.Input, turbo);
                }
            }
        }

    InputHandled:
        if (startPlayback) PlaybackStartRequested?.Invoke();
        if (profileSwitch is not null)
            _ = Task.Run(() => ObserveProfileSwitchAsync(profileSwitch));
        if (stopRequested)
        {
            RecordingStopRequested?.Invoke();
        }
        if (stopPlayback)
        {
            StopPlayback("trigger-stop");
        }
        if (playMacro is not null)
        {
            // Never build a playback plan or send the first input on the
            // low-level hook thread. Windows drops slow hooks and the desktop
            // would stall until the plan finishes.
            _ = Task.Run(() => ObservePlaybackAsync(
                playMacro, playModifiers, holdCancellation, holdInput, playTrigger,
                value.HyperShiftLayer.HasValue, scopedMacroMap));
        }
        if (unhandledRazerKey is not null)
        {
            // The fallback reads and writes the device, never the hook thread.
            _ = Task.Run(() => UnhandledRazerKeyHandler?.Invoke(unhandledRazerKey, unhandledHyperShift));
        }
        return suppress;
    }

    private bool TryConsumeSuppressedInputLocked(
        InputKey key, MacroInputEvent value, ref bool refreshHooks, bool matchingTrigger = false)
    {
        if (!_suppressedInputs.TryGetValue(key, out var pending)) return false;
        if (value.IsDown)
        {
            if (pending.MacroId is null || ProfileSwitchActionCatalog.IsProfileSwitch(pending.MacroId))
                return true;

            // Mouse buttons don't auto-repeat. Toggle still needs a second down after a lost up.
            var retryToggle = pending.Mode == MacroTriggerMode.Toggle &&
                (matchingTrigger || pending.MacroId == _activePlaybackMacroId);
            var now = Environment.TickCount64;
            if (!retryToggle && key.Kind != MacroInputKind.MouseButton &&
                now - pending.DownTick < StaleSuppressedInputMilliseconds)
            {
                _suppressedInputs[key] = pending with { DownTick = now };
                return true;
            }
        }
        else _pendingProfileKeys.Remove(key);

        _suppressedInputs.Remove(key);
        refreshHooks = true;
        pending.HoldCancellation?.Cancel();
        return !value.IsDown;
    }

    private void TrackPhysicalModifier(MacroInputEvent value)
    {
        if (value.Input.Kind != MacroInputKind.Keyboard || !value.Input.IsModifierKey) return;
        lock (_gate)
        {
            if (value.IsDown) _physicalModifierKeys.Add(value.Input.VirtualKey);
            else _physicalModifierKeys.Remove(value.Input.VirtualKey);
        }
    }

    private static MacroModifierKeys ModifierFlag(int virtualKey) => virtualKey switch
    {
        0xA0 or 0xA1 => MacroModifierKeys.Shift,
        0xA2 or 0xA3 => MacroModifierKeys.Control,
        0xA4 or 0xA5 => MacroModifierKeys.Alt,
        0x5B or 0x5C => MacroModifierKeys.Windows,
        _ => MacroModifierKeys.None,
    };

    private (MacroDefinition Macro, MacroTrigger Trigger)? FindTrigger(
        IReadOnlyList<MacroDefinition> macros, MacroInputEvent value)
    {
        (MacroDefinition, MacroTrigger)? fallback = null;
        var layer = value.HyperShiftLayer ?? _hyperShiftHeld;
        var modifiedSideButton = value.Modifiers != MacroModifierKeys.None &&
            value.Input is { Kind: MacroInputKind.MouseButton, MouseButton: 4 or 5 };
        foreach (var macro in macros)
        {
            if (!macro.Enabled)
            {
                TraceSkipped(macro, "disabled");
                continue;
            }
            if (!CanRunMacro(macro))
            {
                TraceSkipped(macro, "no steps or profile switch handler");
                continue;
            }

            var foundFallback = false;
            foreach (var trigger in macro.AllTriggers)
            {
                var exact = trigger.Modifiers == value.Modifiers;
                // A mapped side button acts on its own unless an explicit chord claims the press.
                var canFallback = fallback is null && modifiedSideButton &&
                    trigger.Modifiers == MacroModifierKeys.None &&
                    DeviceBinding(macro, trigger) is { HostKeyboard: false };
                if ((!exact && !canFallback) || trigger.HyperShiftLayer != layer ||
                    !trigger.Input.Matches(value.Input) || !MatchesBindingOwner(macro, trigger, value)) continue;
                if (exact) return (macro, trigger);
                fallback = (macro, trigger);
                foundFallback = true;
            }
            if (!foundFallback) TraceSkipped(macro, "no matching trigger");
        }
        return fallback;
    }

    private static MacroSoftwareBinding? DeviceBinding(MacroDefinition macro, MacroTrigger trigger) =>
        trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);

    private static bool MatchesBindingOwner(
        MacroDefinition macro, MacroTrigger trigger, MacroInputEvent value)
    {
        if (value.HyperShiftLayer is not null && IsAnalogKey(value.Input))
            return Devices.RazerAnalogHostRuntime.MatchesBinding(macro, trigger, value.Input);
        if (value.Input.Kind is not (MacroInputKind.MouseButton or MacroInputKind.MouseWheel)) return true;
        var binding = DeviceBinding(macro, trigger);
        if (binding is null) return true;
        if (value.HyperShiftLayer is null)
            return !Devices.RazerMouseHostMappingSession.RequiresTiltHost(binding.ProductId, trigger.Input);
        if (!trigger.HyperShiftLayer && !value.Input.WheelHorizontal) return true;
        return value.Input.DeviceId is > 0 and <= ushort.MaxValue &&
            RazerProductAliases.Canonical(binding.ProductId) ==
                RazerProductAliases.Canonical((ushort)value.Input.DeviceId) &&
            (string.IsNullOrWhiteSpace(binding.InstanceId) ||
             StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, value.Input.InstanceId));
    }

    private static InputKey KeyOf(MacroInput input) =>
        input.Kind switch
        {
            MacroInputKind.MouseButton or MacroInputKind.MouseWheel => new InputKey(input.Kind, input.MouseButton, false,
                input.DeviceId is > 0 and <= ushort.MaxValue
                    ? RazerProductAliases.Canonical((ushort)input.DeviceId) : input.DeviceId,
                input.InstanceId?.Trim().ToUpperInvariant()),
            MacroInputKind.NagaSideButton => new InputKey(input.Kind, input.SideButton, false,
                input.DeviceId is > 0 and <= ushort.MaxValue
                    ? RazerProductAliases.Canonical((ushort)input.DeviceId) : input.DeviceId,
                input.InstanceId?.Trim().ToUpperInvariant()),
            MacroInputKind.DeviceButton => new InputKey(
                input.Kind,
                input.KeyboardUsage != 0 ? input.KeyboardUsage : (input.VirtualKey << 16) | input.ScanCode,
                input.Extended,
                input.DeviceId, input.InstanceId?.Trim().ToUpperInvariant()),
            MacroInputKind.RazerKey => new InputKey(input.Kind, input.RazerKeyCode, false,
                input.DeviceId, input.InstanceId?.Trim().ToUpperInvariant()),
            MacroInputKind.Keyboard when IsAnalogKey(input) => new InputKey(input.Kind, input.VirtualKey,
                input.Extended, input.DeviceId, input.InstanceId?.Trim().ToUpperInvariant()),
            _ => new InputKey(input.Kind, input.VirtualKey, input.Extended),
        };

    private readonly record struct InputKey(
        MacroInputKind Kind,
        int Code,
        bool Extended,
        int DeviceId = 0,
        string? InstanceId = null);

    private readonly record struct SuppressedInput(
        MacroTriggerMode Mode,
        string? MacroId,
        CancellationTokenSource? HoldCancellation = null,
        long DownTick = 0);

    // A recorded step is one scroll, not a device-specific switch down/up pair.
    private static MacroInput StepInput(MacroInput input) => input.Kind == MacroInputKind.MouseWheel && !IsWheelPulse(input)
        ? new() { Kind = MacroInputKind.MouseWheel, WheelHorizontal = true, WheelDelta = input.WheelDelta } : input;

    private static MacroTrigger AsWheelPress(MacroDefinition macro, MacroTrigger trigger)
    {
        var press = trigger.Clone();
        press.Mode = MacroTriggerMode.Press;
        // A compatibility pulse cannot stop a hold-repeat loop on release.
        if (macro.EffectivePlaybackMode(press) == MacroPlaybackMode.RepeatUntilStopped)
            press.PlaybackMode = MacroPlaybackMode.Once;
        return press;
    }
}
