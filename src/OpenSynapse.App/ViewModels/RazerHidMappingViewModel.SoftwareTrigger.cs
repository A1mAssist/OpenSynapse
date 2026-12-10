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

    private int FindSoftwareMacro(MacroInput input, bool hyperShiftLayer, out MacroTriggerMode mode) =>
        RazerSoftwareMacroTriggerMatcher.FindIndex(_localMacros, input, hyperShiftLayer, out mode);

    private MacroDefinition? FindShortcutMacro(MacroInput input, bool hyperShiftLayer) =>
        _systemMacros.FirstOrDefault(macro =>
            SoftwareShortcutCatalog.ActionOf(macro.Id) is not null &&
            macro.AllTriggers.Any(trigger =>
                trigger.HyperShiftLayer == hyperShiftLayer &&
                trigger.Input.Matches(input)));

    private MacroDefinition? FindProfileSwitchMacro(MacroInput input, bool hyperShiftLayer, byte buttonId) =>
        _systemMacros.FirstOrDefault(macro =>
            ProfileSwitchActionCatalog.TargetOf(macro.Id) is not null &&
            macro.FindTrigger(input, hyperShiftLayer) is not null &&
            (SoftwareBindingFor(macro, input, hyperShiftLayer) is not { ButtonId: > 0 } binding ||
             binding.ButtonId == buttonId));

    private static bool IsBuiltInAction(RazerHidMappingRowViewModel row) =>
        row.Group is RazerHidMappingGroup.WindowsShortcut or RazerHidMappingGroup.SoftwareProfile;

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

    private static MacroDefinition? BuiltInAction(RazerHidMappingRowViewModel row) => row.Group switch
    {
        RazerHidMappingGroup.SoftwareProfile when row.HasSoftwareProfileTarget =>
            ProfileSwitchActionCatalog.CreateMacro(row.SoftwareProfile!),
        RazerHidMappingGroup.WindowsShortcut when row.OptionIndex >= 0 &&
            row.OptionIndex < SoftwareShortcutCatalog.Actions.Count =>
            SoftwareShortcutCatalog.Actions[row.OptionIndex].CreateMacro(),
        _ => null,
    };

    private static string BuiltInActionText(RazerHidMappingRowViewModel row) =>
        row.Group == RazerHidMappingGroup.SoftwareProfile
            ? AppStrings.FormatText("RazerMappingSoftwareProfileApplied", row.SoftwareProfile!)
            : RazerMappingActionNames.Localize(SoftwareShortcutCatalog.Actions[row.OptionIndex].Name);

    private MacroDefinition? FindNativeMouseMacro(MacroInput input, bool hyperShiftLayer) =>
        _systemMacros.FirstOrDefault(macro =>
            NativeMouseButtonCatalog.ActionOf(macro.Id) is not null &&
            macro.AllTriggers.Any(trigger =>
                trigger.HyperShiftLayer == hyperShiftLayer &&
                trigger.Input.Matches(input)));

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
            .FirstOrDefault(binding => binding is not null &&
                binding.Layer == Mode &&
                binding.ButtonId == row.ButtonId);
        if (previous is null && row.SoftwareMacroId is { } macroId &&
            FindMacroById(macroId) is { } macro && ResolveSoftwareTrigger(row.ButtonId) is { } input)
        {
            var current = SoftwareBindingFor(macro, input, LayerIndex == 1);
            if (current?.Layer == Mode && current.ButtonId == row.ButtonId) previous = current;
        }
        if (previous is not null &&
            (backup is null || IsAssignmentWrittenByBinding(row, backup.Assignment)))
        {
            // The old macro left this key Off; its binding holds the true original.
            return new MacroSoftwareBinding
            {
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
        softwareRows.Where(row =>
        {
            var macro = ResolveSoftwareMacro(row);
            var input = ResolveSoftwareTrigger(row.ButtonId);
            // A row that still shows the macro but lost its trigger must be rebound.
            return row.OptionIndex != row.LoadedOptionIndex ||
                row.HasSoftwareModeChanges ||
                !StringComparer.Ordinal.Equals(row.SoftwareMacroId, macro?.Id) ||
                (macro is not null && input is not null &&
                 macro.FindTrigger(input, LayerIndex == 1) is null);
        }).ToHashSet();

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
        var input = _softwareTriggerResolver!(row.ButtonId)!;
        try
        {
            if (RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input))
            {
                var (functionId, data) = BindingAssignment(input, row.ButtonId);
                await _transport.SetAssignmentAsync(
                        row.ButtonId, Mode, functionId, data, cancellationToken)
                    .ConfigureAwait(true);
            }
            else if (backups.FirstOrDefault(item =>
                         ReferenceEquals(item.Row, row))?.Assignment is { } current &&
                     NeedsNativeKeyboardAssignment(row.ButtonId, current) &&
                     NativeKeyboardAssignment(row.ButtonId) is { } native)
            {
                // The device still plays the firmware shortcut, so the physical
                // key never reaches the hook. Give the key back to the keyboard.
                await _transport.SetAssignmentAsync(
                        row.ButtonId, Mode, native.FunctionId, native.Data, cancellationToken)
                    .ConfigureAwait(true);
            }
            else if (_deviceKind == RazerMappingDeviceKind.Mouse &&
                     input.Kind == MacroInputKind.MouseButton &&
                     backups.FirstOrDefault(item =>
                         ReferenceEquals(item.Row, row))?.Assignment is { } mouseCurrent &&
                     (mouseCurrent.FunctionId != RazerHidMappingFunctions.ButtonCode ||
                      mouseCurrent.Data.Count == 0 ||
                      mouseCurrent.Data[0] != row.ButtonId))
            {
                // Same for a mouse button left on a firmware action: the hook
                // only sees the button when the device reports the button.
                await _transport.SetAssignmentAsync(
                        row.ButtonId, Mode, RazerHidMappingFunctions.ButtonCode,
                        [row.ButtonId], cancellationToken)
                    .ConfigureAwait(true);
            }

            var error = await BindSoftwareTriggerAsync(
                    action.Id,
                    input,
                    MacroTriggerMode.Press,
                    MacroPlaybackMode.Once,
                    1,
                    LayerIndex == 1,
                    CreateSoftwareBinding(row, backups, clears),
                    cancellationToken)
                .ConfigureAwait(true);
            if (error is not null)
            {
                throw new InvalidOperationException(error);
            }
        }
        catch
        {
            await RestoreAsync(clears, backups).ConfigureAwait(true);
            throw;
        }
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
            && !RazerKeypadInputCatalog.UsesHostMapping(_productId) && _productId != 0x02EB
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

            var trigger = macro.FindTrigger(input, LayerIndex == 1);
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
        if (_softwareTriggerClearer is null && _keypadMacroTransaction is null)
        {
            return;
        }

        foreach (var clear in clears)
        {
            _log?.Invoke(
                $"software trigger cleared macro={clear.MacroId} " +
                $"code=0x{clear.Trigger.Input.RazerKeyCode:X2} button={clear.SoftwareBinding?.ButtonId}");
            var error = await ClearSoftwareTriggerAsync(
                    clear.MacroId,
                    clear.Trigger.Input,
                    clear.Trigger.HyperShiftLayer,
                    cancellationToken)
                .ConfigureAwait(true);
            if (error is not null)
            {
                throw new InvalidOperationException(error);
            }
        }
    }

    private async Task RestoreSoftwareTriggersAsync(IReadOnlyList<ClearedSoftwareTrigger> clears)
    {
        if (_keypadMacroTransaction is not null) return;
        // Only a cleared trigger needs a binder; without a clearer nothing was removed.
        if (_softwareTriggerBinder is null || _softwareTriggerClearer is null)
        {
            return;
        }

        foreach (var clear in clears)
        {
            try
            {
                var error = await _softwareTriggerBinder(
                        clear.MacroId,
                        clear.Trigger.Input,
                        clear.Trigger.Mode,
                        clear.PlaybackMode,
                        clear.RepeatCount,
                        clear.Trigger.HyperShiftLayer,
                        clear.SoftwareBinding,
                        CancellationToken.None)
                    .ConfigureAwait(true);
                if (error is not null)
                {
                    _log?.Invoke($"software trigger restore failed: {error}");
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _log?.Invoke($"software trigger restore failed: {exception.Message}");
            }
        }
    }

    private async Task RestoreAsync(
        IReadOnlyList<ClearedSoftwareTrigger> clears,
        IReadOnlyList<AssignmentBackup> backups)
    {
        // The keypad transaction owns one rollback after the complete save fails.
        if (UsesHostMappingTransaction) return;
        foreach (var write in _softwareWrites.AsEnumerable().Reverse())
        {
            try
            {
                if (write.Previous is { } previous)
                    await RestoreSoftwareTriggersAsync([previous]).ConfigureAwait(true);
                else if (_softwareTriggerClearer is not null)
                {
                    var error = await _softwareTriggerClearer(write.Id, write.Input, write.Layer,
                        CancellationToken.None).ConfigureAwait(true);
                    if (error is not null) _log?.Invoke($"software action rollback failed: {error}");
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _log?.Invoke($"software action rollback failed: {exception.Message}");
            }
        }
        _softwareWrites.Clear();
        await RestoreSoftwareTriggersAsync(clears).ConfigureAwait(true);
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
        if (error is null) _softwareWrites.Add((macroId, input.Clone(), hyperShiftLayer, previous));
        return error;
    }

    private void CaptureSoftwareSnapshot(string macroId)
    {
        if (!_softwareSnapshots.ContainsKey(macroId) && FindMacroById(macroId) is { } macro)
            _softwareSnapshots.Add(macroId, new MacroBindingSnapshot(macro));
    }

    private Task<string?> ClearSoftwareTriggerAsync(
        string macroId, MacroInput input, bool hyperShiftLayer, CancellationToken cancellationToken)
    {
        if (_keypadMacroTransaction is { } transaction)
            return transaction.ClearAsync(macroId, input, hyperShiftLayer, cancellationToken);
        CaptureSoftwareSnapshot(macroId);
        return _softwareTriggerClearer!(macroId, input, hyperShiftLayer, cancellationToken);
    }
}
