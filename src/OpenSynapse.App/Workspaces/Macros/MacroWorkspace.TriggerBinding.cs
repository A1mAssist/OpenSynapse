using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    public async Task SetVirtualFunctionTriggerAsync(
        MacroKeyChoice key,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!CanEditMacro || SelectedMacro is not { } row) return;

        var error = enabled
            ? await TryApplyMacroBindingAsync(row.Id, key.Input,
                _executionDraft.Trigger, _executionDraft.Playback, _executionDraft.Repeat,
                hyperShiftLayer: false, softwareBinding: null, cancellationToken)
            : await TryClearMacroTriggerAsync(row.Id, key.Input, hyperShiftLayer: false, cancellationToken);
        if (error is not null) StatusText = error;
        else if (!enabled) StatusText = string.Empty;
    }

    private string? PlaybackShortcutConflict(MacroInput input, ProfileDefinition? scoped = null)
    {
        var shortcuts = (scoped ?? _getActiveProfile()).Shortcuts;
        return shortcuts.MacroPlaybackStart?.Matches(input) == true || shortcuts.MacroPlaybackStop?.Matches(input) == true
            ? AppStrings.Text("MacroVirtualTriggerShortcutConflict") : null;
    }

    /// <summary>
    /// Binds a trigger to a named macro without selecting it in the macro editor.
    /// Returns null on success, or the user-facing error when the profile was not changed.
    /// </summary>
    public async Task<string?> TryBindMacroTriggerAsync(
        string macroId,
        MacroInput input,
        MacroTriggerMode mode,
        bool hyperShiftLayer = false,
        CancellationToken cancellationToken = default)
    {
        if (!RazerSoftwareMacroAssignmentPolicy.CanAssign(input))
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        if (PlaybackShortcutConflict(input) is { } shortcutError) return StatusText = shortcutError;

        var row = Items.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.Id, macroId));
        if (row is null)
        {
            return AppStrings.Text("MacroTriggerMacroMissing");
        }

        if (!CanManageMacros || _macroSaveGate.CurrentCount == 0) return AppStrings.Text("MacroLibraryBusy");
        if (IsMacroRecording || IsMacroCountdown)
        {
            return AppStrings.Text("MacroEditBusy");
        }

        if (input.Kind == MacroInputKind.NagaSideButton ||
            input.Kind == MacroInputKind.RazerKey && input.DeviceId is > 0 and <= ushort.MaxValue &&
            OpenSynapse.Windows.Protocols.RazerLegacyMouseMappingCatalog.Find((ushort)input.DeviceId) is not null)
        {
            if (SoftwareTriggerBinder is null)
                return AppStrings.Text("RazerMappingSoftwareRuntimeUnavailable");
            var existing = row.Definition.FindTrigger(input, hyperShiftLayer);
            var binding = existing?.SoftwareBinding ??
                (ReferenceEquals(existing, row.Definition.Trigger) ? row.Definition.SoftwareBinding : null);
            var error = await SoftwareTriggerBinder(macroId, input, mode,
                row.Definition.EffectivePlaybackMode(existing), row.Definition.EffectiveRepeatCount(existing),
                hyperShiftLayer, binding?.Clone(), cancellationToken).ConfigureAwait(true);
            if (error is not null) StatusText = error;
            return error;
        }

        var trigger = new MacroTrigger
        {
            Input = input.Clone(),
            Mode = mode,
            HyperShiftLayer = hyperShiftLayer,
        };
        if (FindTriggerConflict(row.Definition, trigger) is { } conflict)
        {
            var message = AppStrings.FormatText("MacroTriggerConflict", conflict.Name);
            StatusText = message;
            return message;
        }

        var wasDirty = _dirtyMacroIds.Contains(row.Id);
        var previous = new MacroBindingSnapshot(row.Definition);
        if (row.Definition.Trigger is { } primary && SameTriggerBinding(primary, trigger))
            trigger.SoftwareBinding = primary.SoftwareBinding?.Clone();
        else
            row.Definition.SoftwareBinding = null;
        row.SetTrigger(trigger);
        MarkMacroDirty(row);
        if (!await TrySaveMacroProfileAsync(cancellationToken).ConfigureAwait(true))
        {
            var error = StatusText;
            previous.Restore();
            row.Refresh();
            RestoreMacroDirtyState(row.Id, wasDirty);
            return error;
        }

        PublishMacroChanges();
        NotifySelectedMacroChanged();
        StatusText = AppStrings.FormatText(
            "MacroTriggerCaptured",
            MacroRowViewModel.DescribeTrigger(trigger));
        return null;
    }

    /// <summary>
    /// Applies the trigger and execution choices from the mapping page in one save.
    /// Returns null on success, or the user-facing error when the profile was not changed.
    /// </summary>
    public Task<string?> TryApplyMacroBindingAsync(
        string macroId,
        MacroInput input,
        MacroTriggerMode triggerMode,
        MacroPlaybackMode playbackMode,
        int repeatCount,
        bool hyperShiftLayer,
        MacroSoftwareBinding? softwareBinding,
        CancellationToken cancellationToken = default) =>
        TryApplyMacroBindingCoreAsync(macroId, input, triggerMode, playbackMode, repeatCount,
            hyperShiftLayer, softwareBinding, cancellationToken, deferSave: false);

    private MacroRowViewModel? BindingRow(string id, ProfileDefinition? scoped) => scoped is null
        ? Items.FirstOrDefault(item => item.Id == id)
        : scoped.Macros.FirstOrDefault(item => item.Id == id) is { } macro ? new MacroRowViewModel(macro) : null;

    private async Task<string?> TryApplyMacroBindingCoreAsync(
        string macroId,
        MacroInput input,
        MacroTriggerMode triggerMode,
        MacroPlaybackMode playbackMode,
        int repeatCount,
        bool hyperShiftLayer,
        MacroSoftwareBinding? softwareBinding,
        CancellationToken cancellationToken,
        bool deferSave, ProfileDefinition? scoped = null)
    {
        if (!deferSave && _macroSaveGate.CurrentCount == 0) return AppStrings.Text("MacroLibraryBusy");
        if (PlaybackShortcutConflict(input, scoped) is { } shortcutError) return StatusText = shortcutError;
        var row = BindingRow(macroId, scoped);
        if (row is null)
        {
            if (ProfileSwitchActionCatalog.TryParse(macroId, out var profileSwitch))
            {
                if (profileSwitch.Kind == ProfileSwitchKind.Specific)
                {
                    var target = profileSwitch.TargetName ?? string.Empty;
                    if (_getDocument?.Invoke()?.Profiles.ContainsKey(target) != true)
                        return AppStrings.FormatText("RazerMappingSoftwareProfileMissing", target);
                }
                return await TryApplyBuiltInBindingAsync(
                    profileSwitch.Kind == ProfileSwitchKind.Specific
                        ? ProfileSwitchActionCatalog.CreateMacro(profileSwitch.TargetName!)
                        : ProfileSwitchActionCatalog.CreateNavigationMacro(profileSwitch.Kind),
                    input, hyperShiftLayer,
                    softwareBinding, cancellationToken, deferSave, scoped).ConfigureAwait(true);
            }
            if (SoftwareShortcutCatalog.ActionOf(macroId) is { } shortcut)
            {
                return await TryApplyBuiltInBindingAsync(
                        shortcut.CreateMacro(), input, hyperShiftLayer, softwareBinding, cancellationToken, deferSave, scoped)
                    .ConfigureAwait(true);
            }

            return NativeMouseButtonCatalog.ActionOf(macroId) is { } native
                ? await TryApplyBuiltInBindingAsync(
                        native.CreateMacro(), input, hyperShiftLayer, softwareBinding, cancellationToken, deferSave, scoped)
                    .ConfigureAwait(true)
                : AppStrings.Text("MacroTriggerMacroMissing");
        }

        if (!CanManageMacros) return AppStrings.Text("MacroLibraryBusy");
        if (IsMacroRecording || IsMacroCountdown)
        {
            return AppStrings.Text("MacroEditBusy");
        }

        var trigger = new MacroTrigger
        {
            Input = input.Clone(),
            Mode = triggerMode,
            HyperShiftLayer = hyperShiftLayer,
        };
        if (FindTriggerConflict(row.Definition, trigger, scoped?.Macros.Concat(scoped.SystemMacros)) is { } conflict)
        {
            var message = AppStrings.FormatText("MacroTriggerConflict", conflict.Name);
            StatusText = message;
            return message;
        }

        if (!Enum.IsDefined(playbackMode))
        {
            playbackMode = MacroPlaybackMode.Once;
        }

        var wasDirty = _dirtyMacroIds.Contains(row.Id);
        var previous = deferSave ? null : new MacroBindingSnapshot(row.Definition);
        var existing = row.Definition.FindTrigger(input, MacroModifierKeys.None, hyperShiftLayer);
        if (existing is null && row.Definition.Trigger is null)
        {
            existing = trigger;
            row.SetTrigger(trigger);
            row.Definition.SoftwareBinding = softwareBinding?.Clone();
        }
        else if (existing is null)
        {
            trigger.SoftwareBinding = softwareBinding?.Clone();
            row.Definition.AdditionalTriggers.Add(trigger);
            existing = trigger;
        }
        else
        {
            existing.Mode = triggerMode;
            // Two mapping rows can report the same physical key. The first
            // binding owns the assignment; a later alias must not take it over.
            if (softwareBinding is not null &&
                (existing.SoftwareBinding is null ||
                 existing.SoftwareBinding.ButtonId == softwareBinding.ButtonId))
            {
                existing.SoftwareBinding = softwareBinding.Clone();
                if (ReferenceEquals(existing, row.Definition.Trigger))
                {
                    row.Definition.SoftwareBinding = softwareBinding.Clone();
                }
            }
            row.SetTrigger(row.Definition.Trigger);
        }
        // Playback belongs to the key that was bound. Writing it to the
        // definition would let a second key change the first key's behavior.
        existing.PlaybackMode = playbackMode;
        existing.RepeatCount = playbackMode == MacroPlaybackMode.Repeat
            ? Math.Clamp(repeatCount, 1, MacroDefinition.MaxRepeatCount)
            : null;
        row.Refresh();
        if (scoped is null) MarkMacroDirty(row);
        if (deferSave) return null;
        if (!await TrySaveMacroProfileAsync(cancellationToken).ConfigureAwait(true))
        {
            var error = StatusText;
            previous!.Restore();
            row.Refresh();
            RestoreMacroDirtyState(row.Id, wasDirty);
            return error;
        }

        PublishMacroChanges();
        NotifySelectedMacroChanged();
        StatusText = AppStrings.FormatText(
            "MacroTriggerCaptured",
            MacroRowViewModel.DescribeTrigger(trigger));
        return null;
    }

    /// <summary>
    /// Removes one trigger from a macro without changing the editor selection.
    /// Returns null on success, or the user-facing error when the profile was not changed.
    /// </summary>
    public Task<string?> TryClearMacroTriggerAsync(
        string macroId,
        MacroInput input,
        bool hyperShiftLayer,
        CancellationToken cancellationToken = default) =>
        TryClearMacroTriggerCoreAsync(macroId, input, hyperShiftLayer, cancellationToken, deferSave: false);

    private async Task<string?> TryClearMacroTriggerCoreAsync(
        string macroId,
        MacroInput input,
        bool hyperShiftLayer,
        CancellationToken cancellationToken,
        bool deferSave, ProfileDefinition? scoped = null)
    {
        var row = BindingRow(macroId, scoped);
        if (row is null)
        {
            return !IsBuiltInMacro(macroId)
                ? null
                : await TryClearShortcutTriggerAsync(
                        macroId, input, hyperShiftLayer, cancellationToken, deferSave, scoped)
                    .ConfigureAwait(true);
        }

        var trigger = row?.Definition.FindTrigger(input, MacroModifierKeys.None, hyperShiftLayer);
        return row is null || trigger is null
            ? null
            : await ClearMacroTriggersAsync(row, [trigger], cancellationToken, deferSave, scoped).ConfigureAwait(true);
    }

    public Task<string?> TryClearMacroTriggerAsync(
        string macroId,
        CancellationToken cancellationToken = default)
    {
        var row = Items.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.Id, macroId));
        if (row is null && IsBuiltInMacro(macroId))
        {
            return TryClearShortcutTriggersAsync(macroId, cancellationToken);
        }

        var triggers = row?.Definition.AllTriggers.ToArray() ?? [];
        return triggers.Length == 0
            ? Task.FromResult<string?>(null)
            : ClearMacroTriggersAsync(row!, triggers, cancellationToken);
    }

    /// <summary>
    /// A built-in action ignores the trigger/playback choice: the mapping page
    /// only needs the button and the original assignment it has to restore.
    /// </summary>
    private async Task<string?> TryApplyBuiltInBindingAsync(
        MacroDefinition prototype,
        MacroInput input,
        bool hyperShiftLayer,
        MacroSoftwareBinding? softwareBinding,
        CancellationToken cancellationToken,
        bool deferSave = false, ProfileDefinition? scoped = null)
    {
        if (!CanManageMacros) return AppStrings.Text("MacroLibraryBusy");
        if (IsMacroRecording || IsMacroCountdown)
        {
            return AppStrings.Text("MacroEditBusy");
        }

        var profile = scoped ?? _getActiveProfile();
        var stored = profile.SystemMacros.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.Id, prototype.Id));
        var added = stored is null;
        stored ??= prototype;
        var previous = deferSave || added ? null : new MacroBindingSnapshot(stored);
        var previousMode = stored.DefaultTriggerMode;
        var trigger = stored.FindTrigger(input, MacroModifierKeys.None, hyperShiftLayer);
        // A native mouse button is a press-and-hold primitive; a shortcut or
        // profile switch runs once on press.
        var triggerMode = NativeMouseButtonCatalog.ActionOf(prototype.Id) is null
            ? MacroTriggerMode.Press
            : MacroTriggerMode.Hold;
        if (trigger is null)
        {
            trigger = new MacroTrigger
            {
                Input = input.Clone(),
                Mode = triggerMode,
                HyperShiftLayer = hyperShiftLayer,
            };
            stored.AdditionalTriggers.Add(trigger);
        }

        trigger.Mode = triggerMode;
        trigger.SoftwareBinding = softwareBinding?.Clone();
        if (ReferenceEquals(trigger, stored.Trigger)) stored.SoftwareBinding = softwareBinding?.Clone();
        stored.DefaultTriggerMode = triggerMode;
        stored.PlaybackMode = MacroPlaybackMode.Once;
        stored.RepeatCount = 1;
        if (added)
        {
            profile.SystemMacros.Add(stored);
        }

        if (deferSave) return null;
        if (!await TrySaveMacroProfileAsync(cancellationToken, prepareDirtyMacros: false)
                .ConfigureAwait(true))
        {
            var error = StatusText;
            previous?.Restore();
            stored.DefaultTriggerMode = previousMode;
            if (added)
            {
                profile.SystemMacros.Remove(stored);
            }

            return error;
        }

        PublishMacroChanges();
        return null;
    }

    private async Task<string?> TryClearShortcutTriggerAsync(
        string macroId,
        MacroInput input,
        bool hyperShiftLayer,
        CancellationToken cancellationToken,
        bool deferSave = false, ProfileDefinition? scoped = null)
    {
        var stored = scoped is null ? FindSystemMacro(macroId) : scoped.SystemMacros.FirstOrDefault(m => m.Id == macroId);
        var trigger = stored?.FindTrigger(input, MacroModifierKeys.None, hyperShiftLayer);
        return stored is null || trigger is null
            ? null
            : await RemoveSystemMacroTriggersAsync(stored, [trigger], cancellationToken, deferSave, scoped)
                .ConfigureAwait(true);
    }

    private Task<string?> TryClearShortcutTriggersAsync(
        string macroId,
        CancellationToken cancellationToken)
    {
        var stored = FindSystemMacro(macroId);
        return stored is null || !stored.AllTriggers.Any()
            ? Task.FromResult<string?>(null)
            : RemoveSystemMacroTriggersAsync(stored, stored.AllTriggers.ToArray(), cancellationToken);
    }

    private MacroDefinition? FindSystemMacro(string macroId) =>
        _getActiveProfile().SystemMacros.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.Id, macroId));

    private static bool IsBuiltInMacro(string macroId) =>
        ProfileSwitchActionCatalog.IsProfileSwitch(macroId) ||
        SoftwareShortcutCatalog.ActionOf(macroId) is not null ||
        NativeMouseButtonCatalog.ActionOf(macroId) is not null;

    private static void RemoveBindings(MacroDefinition macro, IReadOnlyList<MacroTrigger> triggers)
    {
        var removed = triggers.ToHashSet();
        macro.AdditionalTriggers.RemoveAll(removed.Contains);
        if (macro.Trigger is not { } primary || !removed.Contains(primary)) return;
        macro.Trigger = macro.AdditionalTriggers.FirstOrDefault();
        if (macro.Trigger is not null) macro.AdditionalTriggers.RemoveAt(0);
        macro.SoftwareBinding = macro.Trigger?.SoftwareBinding?.Clone();
    }

    private async Task<string?> RemoveSystemMacroTriggersAsync(
        MacroDefinition stored,
        IReadOnlyList<MacroTrigger> triggers,
        CancellationToken cancellationToken,
        bool deferSave = false, ProfileDefinition? scoped = null)
    {
        if (!CanManageMacros || !deferSave && _macroSaveGate.CurrentCount == 0)
            return AppStrings.Text("MacroLibraryBusy");
        if (IsMacroRecording || IsMacroCountdown)
        {
            return AppStrings.Text("MacroEditBusy");
        }

        MacroSoftwareBinding[] keypadBindings = deferSave ? [] : KeypadSoftwareBindings(stored, triggers);
        await using var restoration = await BeginBindingRestoreAsync(keypadBindings, cancellationToken)
            .ConfigureAwait(true);
        if (keypadBindings.Length > 0 && restoration is null)
            return AppStrings.Text("MacroTriggerRestoreFailed");

        var previous = deferSave ? null : new MacroBindingSnapshot(stored);
        RemoveBindings(stored, triggers);
        var profile = scoped ?? _getActiveProfile();
        var dropping = !stored.AllTriggers.Any();
        var index = profile.SystemMacros.IndexOf(stored);
        if (dropping) profile.SystemMacros.Remove(stored);

        if (deferSave) return null;
        if (!await TrySaveMacroProfileAsync(cancellationToken, prepareDirtyMacros: false)
                .ConfigureAwait(true))
        {
            var error = StatusText;
            if (dropping && index >= 0)
            {
                profile.SystemMacros.Insert(Math.Min(index, profile.SystemMacros.Count), stored);
            }

            previous!.Restore();
            return error;
        }

        restoration?.Commit();
        PublishMacroChanges();
        return null;
    }

    private async Task<string?> ClearMacroTriggersAsync(
        MacroRowViewModel row,
        IReadOnlyList<MacroTrigger> triggers,
        CancellationToken cancellationToken,
        bool deferSave = false, ProfileDefinition? scoped = null)
    {
        if (triggers.Count == 0) return null;
        if (!CanManageMacros || !deferSave && _macroSaveGate.CurrentCount == 0)
            return AppStrings.Text("MacroLibraryBusy");
        if (IsMacroRecording || IsMacroCountdown)
        {
            return AppStrings.Text("MacroEditBusy");
        }

        MacroSoftwareBinding[] keypadBindings = deferSave ? [] : KeypadSoftwareBindings(row.Definition, triggers);
        await using var restoration = await BeginBindingRestoreAsync(keypadBindings, cancellationToken)
            .ConfigureAwait(true);
        if (keypadBindings.Length > 0 && restoration is null)
            return AppStrings.Text("MacroTriggerRestoreFailed");

        var wasDirty = _dirtyMacroIds.Contains(row.Id);
        var previous = deferSave ? null : new MacroBindingSnapshot(row.Definition);
        RemoveBindings(row.Definition, triggers);
        row.Refresh();
        if (scoped is null) MarkMacroDirty(row);
        if (deferSave) return null;
        if (!await TrySaveMacroProfileAsync(cancellationToken).ConfigureAwait(true))
        {
            var error = StatusText;
            previous!.Restore();
            row.Refresh();
            RestoreMacroDirtyState(row.Id, wasDirty);
            return error;
        }

        restoration?.Commit();
        PublishMacroChanges();
        NotifySelectedMacroChanged();
        return null;
    }
}
