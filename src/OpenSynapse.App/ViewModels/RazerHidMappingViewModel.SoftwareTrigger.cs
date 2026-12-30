using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private readonly Func<string, MacroInput, bool, CancellationToken, Task<string?>>?
        _softwareTriggerClearer;

    private readonly List<(string Id, MacroInput Input, bool Layer,
        ClearedSoftwareTrigger? Previous)> _softwareWrites = [];
    private readonly Dictionary<string, MacroBindingSnapshot> _softwareSnapshots = new(StringComparer.Ordinal);

    private sealed record ClearedSoftwareTrigger(
        string MacroId,
        MacroTrigger Trigger,
        MacroPlaybackMode PlaybackMode,
        int RepeatCount,
        MacroSoftwareBinding? SoftwareBinding);

    private MacroDefinition? FindShortcutMacro(MacroInput input, bool hyperShiftLayer, byte buttonId) =>
        _systemMacros.FirstOrDefault(macro =>
            macro.Enabled && SoftwareShortcutCatalog.ActionOf(macro.Id) is not null &&
            RazerSoftwareMacroTriggerMatcher.FindTrigger(macro, input, hyperShiftLayer, buttonId) is not null);

    private MacroDefinition? FindProfileSwitchMacro(MacroInput input, bool hyperShiftLayer, byte buttonId) =>
        _systemMacros.FirstOrDefault(macro =>
            macro.Enabled && ProfileSwitchActionCatalog.IsProfileSwitch(macro.Id) &&
            RazerSoftwareMacroTriggerMatcher.FindTrigger(macro, input, hyperShiftLayer, buttonId) is not null);

    // Keypads use their own host/onboard mapping runtime. Only the firmware-key
    // keyboards need a raw Win chord lifted into a host-played shortcut.
    private bool UsesHostWindowsChords =>
        _deviceKind == RazerMappingDeviceKind.Keyboard &&
        !UsesHostKeyboard && !RazerKeypadInputCatalog.UsesHostMapping(_productId) &&
        _productId != 0x02EB;

    private bool IsBuiltInAction(RazerHidMappingRowViewModel row) =>
        row.Group is RazerHidMappingGroup.WindowsShortcut or RazerHidMappingGroup.SoftwareProfile or
            RazerHidMappingGroup.SoftwareProfileNavigation ||
        UsesHostWindowsChords && row.TryGetHostWindowsChord(out _, out _);

    /// <summary>
    /// A mouse preset made of a plain Ctrl/Alt chord is written to the firmware,
    /// using the same bytes the keyboard row writes. The software path needs the
    /// host to observe the press and replay the chord, which fails when the
    /// button never reaches the hook or the target app blocks SendInput. Win
    /// chords stay in software because the firmware leaves the Windows key held.
    /// </summary>
    private bool UsesFirmwareShortcut(RazerHidMappingRowViewModel row) =>
        _canWrite &&
        _deviceKind == RazerMappingDeviceKind.Mouse &&
        !row.IsHostOnly &&
        row.Group == RazerHidMappingGroup.WindowsShortcut &&
        RazerHidMappingActions.FirmwareShortcut(row.OptionIndex) is not null;

    private MacroDefinition? BuiltInAction(RazerHidMappingRowViewModel row) => row.Group switch
    {
        RazerHidMappingGroup.SoftwareProfile when row.HasSoftwareProfileTarget =>
            ProfileSwitchActionCatalog.CreateMacro(row.SoftwareProfile!),
        RazerHidMappingGroup.SoftwareProfileNavigation when row.SoftwareNavigation is { } navigation =>
            ProfileSwitchActionCatalog.CreateNavigationMacro(navigation),
        RazerHidMappingGroup.WindowsShortcut when row.OptionIndex >= 0 &&
            row.OptionIndex < SoftwareShortcutCatalog.Actions.Count =>
            SoftwareShortcutCatalog.Actions[row.OptionIndex].CreateMacro(),
        _ when UsesHostWindowsChords &&
            row.TryGetHostWindowsChord(out var modifierMask, out var hidUsage) &&
            SoftwareChordShortcutCatalog.ActionFor(modifierMask, hidUsage) is { } chord =>
            chord.CreateMacro(),
        _ => null,
    };

    private string BuiltInActionText(RazerHidMappingRowViewModel row)
    {
        if (UsesHostWindowsChords &&
            row.TryGetHostWindowsChord(out var modifierMask, out var hidUsage))
        {
            return RazerMappingActionNames.Localize(
                SoftwareChordShortcutCatalog.Describe(modifierMask, hidUsage));
        }

        return row.Group switch
        {
            RazerHidMappingGroup.SoftwareProfile =>
                AppStrings.FormatText("RazerMappingSoftwareProfileApplied", row.SoftwareProfile!),
            RazerHidMappingGroup.SoftwareProfileNavigation when row.SoftwareNavigation is { } navigation =>
                RazerMappingActionNames.SoftwareProfileNavigationName(navigation),
            _ => RazerMappingActionNames.Localize(SoftwareShortcutCatalog.Actions[row.OptionIndex].Name),
        };
    }

    private MacroDefinition? FindNativeMouseMacro(MacroInput input, bool hyperShiftLayer, byte buttonId) =>
        _systemMacros.FirstOrDefault(macro =>
            macro.Enabled && NativeMouseButtonCatalog.ActionOf(macro.Id) is not null &&
            RazerSoftwareMacroTriggerMatcher.FindTrigger(macro, input, hyperShiftLayer, buttonId) is not null);

    /// <summary>The macro that would intercept this key after the pending edits are saved.</summary>
    private MacroDefinition? FindHostOwner(MacroInput input, bool hyperShiftLayer)
    {
        var owners = _localMacros.Concat(_systemMacros).Where(macro =>
            macro.Enabled && macro.FindTrigger(input, hyperShiftLayer) is not null).ToArray();
        var rows = Rows.Where(row => ResolveSoftwareTrigger(row.ButtonId) is { } source &&
            source.Matches(input)).ToArray();
        var pending = rows.Where(row => row.CanApply &&
            (_canWrite || IsBuiltInAction(row) ||
             row.Group == RazerHidMappingGroup.Macro && row.MacroTarget == MacroExecutionTarget.Software))
            .ToArray();

        foreach (var row in pending)
        {
            // New bindings are written after remap planning; keep the old owner for its original assignment.
            if (row.Group == RazerHidMappingGroup.Macro && row.MacroTarget == MacroExecutionTarget.Software &&
                ResolveSoftwareMacro(row) is { Enabled: true } macro)
                return owners.FirstOrDefault() ?? macro;
            if (BuiltInAction(row) is { } action)
                return owners.FirstOrDefault() ?? action;
        }

        return owners.FirstOrDefault(owner =>
            !pending.Any(row => StringComparer.Ordinal.Equals(row.SoftwareMacroId, owner.Id)) ||
            rows.Any(row => StringComparer.Ordinal.Equals(row.SoftwareMacroId, owner.Id) &&
                (!pending.Contains(row) ||
                 row.Group == RazerHidMappingGroup.MouseButton &&
                 NativeMouseButtonCatalog.ActionOf(owner.Id) is { } native &&
                 RazerHidMappingActions.TryGetMouseButtonId(row.OptionIndex, out var target) &&
                 target == native.Button && target != row.ButtonId)));
    }

    private static MacroSoftwareBinding? SoftwareBindingFor(
        MacroDefinition macro,
        MacroInput input,
        bool hyperShiftLayer)
    {
        var trigger = macro.FindTrigger(input, hyperShiftLayer);
        var binding = trigger?.SoftwareBinding ??
            (trigger is not null && ReferenceEquals(trigger, macro.Trigger)
                ? macro.SoftwareBinding
                : null);
        return binding?.Clone();
    }

    // RefreshMacroContextAsync rebases the selection by ID before replacing its options.
    private MacroDefinition? ResolveSoftwareMacro(RazerHidMappingRowViewModel row)
    {
        if (row.OptionIndex < 0)
        {
            return null;
        }
        return row.OptionIndex < _localMacros.Count
            ? _localMacros[row.OptionIndex]
            : null;
    }

    private MacroSoftwareBinding? CreateSoftwareBinding(
        RazerHidMappingRowViewModel row,
        IReadOnlyList<AssignmentBackup> backups,
        IReadOnlyList<ClearedSoftwareTrigger> clears)
    {
        if (row.IsHostOnly)
        {
            return null;
        }

        var backup = backups.FirstOrDefault(item => ReferenceEquals(item.Row, row));
        var previous = clears
            .Select(item => item.SoftwareBinding)
            .FirstOrDefault(binding => binding is not null && BindingBelongsToDevice(binding) &&
                binding.Layer == Mode &&
                binding.ButtonId == row.ButtonId);
        if (previous is null && row.SoftwareMacroId is { } macroId &&
            FindMacroById(macroId) is { } macro && ResolveSoftwareTrigger(row.ButtonId) is { } input)
        {
            var current = SoftwareBindingFor(macro, input, LayerIndex == 1);
            if (current?.Layer == Mode && current.ButtonId == row.ButtonId && BindingBelongsToDevice(current))
                previous = current;
        }
        if (previous is not null &&
            (backup is null || IsAssignmentWrittenByBinding(row, backup.Assignment)))
        {
            // The old macro left this key Off; its binding holds the true original.
            return new MacroSoftwareBinding
            {
                HostKeyboard = UsesHostKeyboard,
                ProductId = _productId,
                InstanceId = previous.InstanceId ?? DeviceInstanceId,
                Layer = Mode,
                ButtonId = row.ButtonId,
                OriginalFunctionId = previous.OriginalFunctionId,
                OriginalData = previous.OriginalData.ToList(),
            };
        }

        return backup is null
            ? null
            : new MacroSoftwareBinding
            {
                HostKeyboard = UsesHostKeyboard,
                ProductId = _productId,
                InstanceId = DeviceInstanceId,
                Layer = Mode,
                ButtonId = row.ButtonId,
                OriginalFunctionId = backup.Assignment.FunctionId,
                OriginalData = backup.Assignment.Data.ToList(),
            };
    }

    // A stale mapping page must not rewrite a macro-editor change. New
    // bindings and rows whose mode/repeat values changed are written;
    // everything else is left alone.
    private HashSet<RazerHidMappingRowViewModel> SoftwareModeRows(
        IReadOnlyList<RazerHidMappingRowViewModel> softwareRows) =>
        softwareRows.Where(row => row.OptionIndex != row.LoadedOptionIndex ||
            row.HasSoftwareModeChanges ||
            !StringComparer.Ordinal.Equals(row.SoftwareMacroId, ResolveSoftwareMacro(row)?.Id)).ToHashSet();

    private async Task WriteSoftwareModeRowAsync(
        RazerHidMappingRowViewModel row,
        IReadOnlyList<AssignmentBackup> backups,
        IReadOnlyList<ClearedSoftwareTrigger> clears,
        CancellationToken cancellationToken)
    {
        var macro = ResolveSoftwareMacro(row)!;
        var input = ResolveSoftwareTrigger(row.ButtonId)!;
        var error = await BindSoftwareTriggerAsync(
                macro.Id,
                input,
                row.TriggerMode,
                row.ExecutionMode,
                row.EffectiveExecutionRepeatCount,
                LayerIndex == 1,
                CreateSoftwareBinding(row, backups, clears),
                cancellationToken)
            .ConfigureAwait(true);
        if (error is not null)
        {
            throw new InvalidOperationException(error);
        }

    }

    private string? ValidateSoftwareMacro(MacroDefinition macro, MacroPlaybackMode playbackMode) =>
        !macro.Enabled ? AppStrings.FormatText("RazerMappingMacroDisabled", macro.Name) :
        macro.Steps.Count == 0 ? AppStrings.Text("MacroEmpty") :
        MacroValidator.Validate(macro, MacroDocumentService.IndexById(_localMacros), playbackMode) switch
        {
            MacroValidationFailure.StepIncomplete => AppStrings.Text("MacroStepIncomplete"),
            MacroValidationFailure.ReferenceInvalid => AppStrings.Text("MacroReferenceInvalid"),
            MacroValidationFailure.HoldRequiresSinglePlayback => AppStrings.Text("MacroHoldRequiresSinglePlayback"),
            _ => null,
        };

    /// <summary>
    /// A built-in software action is never written to the device. The button keeps
    /// reporting (or is turned off for private keys) and the runtime plays the
    /// sequence, exactly like a software macro.
    /// </summary>
    private async Task WriteShortcutRowAsync(
        RazerHidMappingRowViewModel row,
        IReadOnlyList<AssignmentBackup> backups,
        IReadOnlyList<ClearedSoftwareTrigger> clears,
        CancellationToken cancellationToken)
    {
        var action = BuiltInAction(row) ?? throw new InvalidOperationException(
            AppStrings.Text("RazerMappingMacroSelectionMissing"));
        var input = ResolveSoftwareTrigger(row.ButtonId)!;
        var error = await BindSoftwareTriggerAsync(
                action.Id, input, MacroTriggerMode.Press, MacroPlaybackMode.Once, 1,
                LayerIndex == 1, CreateSoftwareBinding(row, backups, clears), cancellationToken)
            .ConfigureAwait(true);
        if (error is not null) throw new InvalidOperationException(error);
    }

    private static int SoftwareTriggerModeIndex(MacroTriggerMode mode) =>
        RazerHidMappingRowViewModel.IndexOf(mode);

    private bool NeedsNativeKeyboardAssignment(byte buttonId, RazerMappingAssignment assignment) =>
        _catalog is not RazerViperMappingActionCatalog &&
        NativeKeyboardAssignment(buttonId) is { } native &&
        (assignment.FunctionId != native.FunctionId ||
         !assignment.Data.SequenceEqual(native.Data));

    private (byte FunctionId, byte[] Data)? NativeKeyboardAssignment(byte buttonId) =>
        _deviceKind == RazerMappingDeviceKind.Keyboard
            // Keypad rows are firmware ids; writing one as a key code lands on another key.
            && !UsesHostKeyboard && !RazerKeypadInputCatalog.UsesHostMapping(_productId) && _productId != 0x02EB
            ? RazerHidMappingActions.NativeKeyboardAssignment(buttonId, _productId)
            : null;

    /// <summary>
    /// The triggers a pending key is about to abandon: the row had a software macro
    /// and its next action is not that same macro.
    /// </summary>
    private ClearedSoftwareTrigger[] SoftwareTriggersToClear(
        IReadOnlyList<RazerHidMappingRowViewModel> pending)
    {
        // A private key can be reached from more than one mapping row. Keep the
        // trigger claimed by input, not by row, or moving the alias row clears
        // the binding the real row still needs.
        var claims = new List<RazerSoftwareMacroTriggerMatcher.Claim>();
        // Keep also preserves unavailable legacy bindings shared by multiple rows.
        foreach (var row in Rows.Where(row => row.Group == RazerHidMappingGroup.Keep))
        {
            if (row.SoftwareMacroId is { } macroId &&
                FindMacroById(macroId) is { } macro &&
                ResolveSoftwareTrigger(row.ButtonId) is { } input &&
                macro.FindTrigger(input, LayerIndex == 1) is not null)
            {
                claims.Add(new RazerSoftwareMacroTriggerMatcher.Claim(
                    macroId, input, LayerIndex == 1));
            }
        }
        // A row that is still a software macro row keeps its trigger even when
        // it is not part of this save. Otherwise saving a different key could
        // clear the macro that the other key still owns.
        foreach (var row in Rows.Where(row =>
                     row.Group == RazerHidMappingGroup.Macro &&
                     row.MacroTarget == MacroExecutionTarget.Software))
        {
            if (ResolveSoftwareMacro(row) is { } macro &&
                ResolveSoftwareTrigger(row.ButtonId) is { } input)
            {
                claims.Add(new RazerSoftwareMacroTriggerMatcher.Claim(
                    macro.Id, input, LayerIndex == 1));
            }
        }
        foreach (var row in Rows.Where(row => IsBuiltInAction(row) &&
                     !(pending.Contains(row) && UsesFirmwareShortcut(row))))
        {
            if (BuiltInAction(row) is { } action && ResolveSoftwareTrigger(row.ButtonId) is { } input)
            {
                claims.Add(new RazerSoftwareMacroTriggerMatcher.Claim(
                    action.Id,
                    input,
                    LayerIndex == 1));
            }
        }
        // A host remap owns a native-button macro for the source key. Without this
        // claim the next save would treat that binding as orphaned and clear it.
        foreach (var row in pending.Where(row => row.Group == RazerHidMappingGroup.MouseButton))
        {
            if (PreviewHostRemap(row) is { Outcome: HostRemapOutcome.HostInject } plan &&
                ResolveSoftwareTrigger(row.ButtonId) is { } input)
            {
                claims.Add(new RazerSoftwareMacroTriggerMatcher.Claim(
                    NativeMouseButtonCatalog.MacroId(plan.TargetButtonId),
                    input,
                    LayerIndex == 1));
            }
        }

        var clears = new List<ClearedSoftwareTrigger>();
        // "Keep" means leave the key alone. A page reset can put a loaded macro
        // row back on Keep; treating that as an intentional move would delete a
        // trigger another key still uses.
        foreach (var row in pending)
        {
            if (row.SoftwareMacroId is not { } oldId)
            {
                continue;
            }

            var input = ResolveSoftwareTrigger(row.ButtonId);
            var macro = FindMacroById(oldId);
            if (input is null || macro is null)
            {
                continue;
            }

            var trigger = RazerSoftwareMacroTriggerMatcher.FindTrigger(macro, input, LayerIndex == 1, row.ButtonId);
            if (trigger is null)
            {
                continue;
            }

            if (RazerSoftwareMacroTriggerMatcher.IsClaimed(oldId, trigger, claims))
            {
                continue;
            }

            if (clears.Any(item =>
                    StringComparer.Ordinal.Equals(item.MacroId, oldId) &&
                    item.Trigger.HyperShiftLayer == trigger.HyperShiftLayer &&
                    item.Trigger.Input.Matches(trigger.Input)))
            {
                continue;
            }

            var binding = trigger.SoftwareBinding ??
                (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
            clears.Add(new ClearedSoftwareTrigger(
                oldId,
                trigger.Clone(),
                macro.EffectivePlaybackMode(trigger),
                macro.EffectiveRepeatCount(trigger),
                binding?.Clone()));
        }

        return clears.ToArray();
    }

    private MacroDefinition? FindMacroById(string macroId) =>
        _localMacros.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, macroId)) ??
        _systemMacros.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.Id, macroId));

    private async Task ClearSoftwareTriggersAsync(
        IReadOnlyList<ClearedSoftwareTrigger> clears,
        CancellationToken cancellationToken)
    {
        if (clears.Count == 0) return;
        if (_keypadMacroTransaction is null && (_softwareTriggerClearer is null || _softwareTriggerBinder is null))
            throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroSoftwareUnavailable"));

        foreach (var clear in clears)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trigger = clear.Trigger;
            string? error;
            if (_keypadMacroTransaction is { } transaction)
            {
                error = await transaction.ClearAsync(clear.MacroId, trigger.Input, trigger.HyperShiftLayer,
                    cancellationToken).ConfigureAwait(true);
            }
            else
            {
                CaptureSoftwareSnapshot(clear.MacroId);
                // A callback can remove an input before throwing. Record only this
                // input, never every pending key that happens to share its macro.
                var cleared = false;
                try
                {
                    error = await _softwareTriggerClearer!(clear.MacroId, trigger.Input,
                        trigger.HyperShiftLayer, cancellationToken).ConfigureAwait(true);
                    cleared = error is null;
                }
                finally
                {
                    if (cleared || FindMacroById(clear.MacroId)?.FindTrigger(trigger.Input, trigger.HyperShiftLayer) is null)
                        _softwareWrites.Add((clear.MacroId, trigger.Input, trigger.HyperShiftLayer, clear));
                }
            }
            if (error is not null) throw new InvalidOperationException(error);
            _log?.Invoke($"software trigger cleared macro={clear.MacroId} pid=0x{_productId:X4} " +
                $"input={trigger.Input.Kind} code=0x{trigger.Input.RazerKeyCode:X2} button={clear.SoftwareBinding?.ButtonId} layer={Mode}");
        }
    }

    private async Task RestoreAsync(IReadOnlyList<AssignmentBackup> backups)
    {
        // The keypad transaction owns one rollback after the complete save fails.
        if (UsesHostMappingTransaction) return;
        foreach (var write in _softwareWrites.AsEnumerable().Reverse())
        {
            try
            {
                string? error;
                if (write.Previous is { } previous)
                {
                    error = await _softwareTriggerBinder!(previous.MacroId, previous.Trigger.Input,
                        previous.Trigger.Mode, previous.PlaybackMode, previous.RepeatCount,
                        previous.Trigger.HyperShiftLayer, previous.SoftwareBinding, CancellationToken.None)
                        .ConfigureAwait(true);
                }
                else if (_softwareTriggerClearer is not null)
                {
                    error = await _softwareTriggerClearer(write.Id, write.Input, write.Layer,
                        CancellationToken.None).ConfigureAwait(true);
                }
                else continue;
                if (error is not null) _log?.Invoke($"software action rollback failed: {error}");
            }
            catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
            {
                _log?.Invoke($"software action rollback failed: {exception.Message}");
            }
        }
        _softwareWrites.Clear();
        foreach (var snapshot in _softwareSnapshots.Values) snapshot.Restore();
        _softwareSnapshots.Clear();
        await RestoreAssignmentsAsync(backups).ConfigureAwait(true);
    }

    private async Task<string?> BindSoftwareTriggerAsync(
        string macroId, MacroInput input, MacroTriggerMode mode, MacroPlaybackMode playback,
        int repeat, bool hyperShiftLayer, MacroSoftwareBinding? binding, CancellationToken cancellationToken)
    {
        if (!RazerSoftwareMacroAssignmentPolicy.CanAssign(input, _productId))
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        if (_keypadMacroTransaction is { } transaction)
            return await transaction.BindAsync(macroId, input, mode, playback, repeat, hyperShiftLayer,
                binding, cancellationToken).ConfigureAwait(true);

        CaptureSoftwareSnapshot(macroId);
        var stored = FindMacroById(macroId);
        var previous = stored?.FindTrigger(input, hyperShiftLayer) is { } trigger
            ? new ClearedSoftwareTrigger(macroId, trigger.Clone(), stored.EffectivePlaybackMode(trigger),
                stored.EffectiveRepeatCount(trigger), SoftwareBindingFor(stored, input, hyperShiftLayer))
            : null;
        var error = await _softwareTriggerBinder!(macroId, input, mode, playback, repeat,
            hyperShiftLayer, binding, cancellationToken).ConfigureAwait(true);
        if (input is { Kind: MacroInputKind.MouseWheel, WheelHorizontal: true })
            _log?.Invoke($"tilt binding pid=0x{_productId:X4} button=0x{binding?.ButtonId:X2} layer={Mode} " +
                $"macro={macroId} mode={mode} saved={error is null}");
        if (error is null) _softwareWrites.Add((macroId, input.Clone(), hyperShiftLayer, previous));
        return error;
    }

    private void CaptureSoftwareSnapshot(string macroId)
    {
        if (!_softwareSnapshots.ContainsKey(macroId) && FindMacroById(macroId) is { } macro)
            _softwareSnapshots.Add(macroId, new MacroBindingSnapshot(macro));
    }
}
