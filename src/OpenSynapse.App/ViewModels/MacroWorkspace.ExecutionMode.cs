using Microsoft.UI.Xaml;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    private static readonly MacroTriggerMode[] EditableTriggerModes =
        [MacroTriggerMode.Press, MacroTriggerMode.Hold, MacroTriggerMode.Toggle, MacroTriggerMode.HoldRepeat];
    private static readonly MacroPlaybackMode[] OnceOrRepeat = [MacroPlaybackMode.Once, MacroPlaybackMode.Repeat];
    private static readonly MacroPlaybackMode[] OnceRepeatOrContinuous =
        [MacroPlaybackMode.Once, MacroPlaybackMode.Repeat, MacroPlaybackMode.RepeatUntilStopped];
    private static readonly MacroPlaybackMode[] ContinuousOnly = [MacroPlaybackMode.RepeatUntilStopped];
    private MacroRowViewModel? _executionRow;
    private bool _notifyingExecutionMode;
    private (MacroTriggerMode Trigger, MacroPlaybackMode Playback, int Repeat) _executionDraft;
    private (MacroTriggerMode Trigger, MacroPlaybackMode Playback, int Repeat) _executionConfirmed;

    public IReadOnlyList<string> MacroTriggerModeOptions => AppStrings.Texts(
        "MacroTriggerModePress", "RazerMappingMacroTriggerHold",
        "RazerMappingMacroPlaybackToggle", "RazerMappingMacroPlaybackHoldRepeat");

    public MacroTriggerMode MacroTriggerMode => _executionDraft.Trigger;

    public int MacroTriggerModeIndex
    {
        get => Math.Max(0, Array.IndexOf(EditableTriggerModes, MacroTriggerMode));
        set
        {
            if (_notifyingExecutionMode || !CanEditMacro || value < 0 || value >= EditableTriggerModes.Length ||
                MacroTriggerMode == EditableTriggerModes[value]) return;
            var mode = EditableTriggerModes[value];
            var playback = mode == MacroTriggerMode.HoldRepeat ? MacroPlaybackMode.RepeatUntilStopped
                : MacroTriggerMode == MacroTriggerMode.HoldRepeat ? MacroPlaybackMode.Once
                : MacroPlaybackChoices.Normalize(mode, _executionDraft.Playback);
            _executionDraft = (mode, playback, playback == MacroPlaybackMode.Repeat ? _executionDraft.Repeat : 1);
            NotifyExecutionModeChanged(optionsChanged: true);
        }
    }

    public IReadOnlyList<string> MacroExecutionOptions => MacroTriggerMode switch
    {
        MacroTriggerMode.Toggle => AppStrings.Texts("RazerMappingMacroPlaybackOnce", "RazerMappingMacroPlaybackRepeat", "RazerMappingMacroPlaybackContinuous"),
        MacroTriggerMode.HoldRepeat => AppStrings.Texts("RazerMappingMacroPlaybackContinuous"),
        _ => AppStrings.Texts("RazerMappingMacroPlaybackOnce", "RazerMappingMacroPlaybackRepeat"),
    };

    public int MacroExecutionModeIndex
    {
        get => Math.Max(0, Array.IndexOf(PlaybackModes, _executionDraft.Playback));
        set
        {
            if (_notifyingExecutionMode || !CanEditMacro || value < 0 || value >= PlaybackModes.Length ||
                _executionDraft.Playback == PlaybackModes[value]) return;
            _executionDraft.Playback = PlaybackModes[value];
            if (_executionDraft.Playback != MacroPlaybackMode.Repeat) _executionDraft.Repeat = 1;
            NotifyExecutionModeChanged();
        }
    }

    public double MacroExecutionRepeatCount
    {
        get => _executionDraft.Repeat;
        set
        {
            if (_notifyingExecutionMode || !CanEditMacro || !double.IsFinite(value)) return;
            var count = (int)Math.Clamp(Math.Round(value), 1, MacroDefinition.MaxRepeatCount);
            if (_executionDraft.Repeat == count) return;
            _executionDraft.Repeat = count;
            NotifyExecutionModeChanged();
        }
    }

    public Visibility MacroExecutionModeVisibility => MacroTriggerMode == MacroTriggerMode.HoldRepeat
        ? Visibility.Collapsed : Visibility.Visible;
    public Visibility MacroExecutionRepeatVisibility => _executionDraft.Playback == MacroPlaybackMode.Repeat
        ? Visibility.Visible : Visibility.Collapsed;
    public string MacroExecutionSummary => SelectedMacro is null ? string.Empty : AppStrings.FormatText(
        "MacroExecutionSummary", _executionDraft.Playback switch
        {
            MacroPlaybackMode.Repeat => AppStrings.FormatText("MacroExecutionRepeatValue", _executionDraft.Repeat),
            MacroPlaybackMode.RepeatUntilStopped => AppStrings.Text("RazerMappingMacroPlaybackContinuous"),
            _ => AppStrings.Text("RazerMappingMacroPlaybackOnce"),
        });

    internal void SyncExecutionModeFromSelection()
    {
        // Selection and binding refresh must never write defaults back into a macro.
        if (!ReferenceEquals(_executionRow, SelectedMacro) || _executionDraft == _executionConfirmed)
        {
            _executionRow = SelectedMacro;
            var macro = SelectedMacro?.Definition;
            var trigger = macro?.Trigger;
            var mode = trigger?.Mode ?? macro?.DefaultTriggerMode ?? MacroTriggerMode.Press;
            var playback = mode == MacroTriggerMode.HoldRepeat ? MacroPlaybackMode.RepeatUntilStopped
                : MacroPlaybackChoices.Normalize(mode, macro?.EffectivePlaybackMode(trigger) ?? MacroPlaybackMode.Once);
            _executionDraft = _executionConfirmed = (mode, playback, macro?.EffectiveRepeatCount(trigger) ?? 1);
        }
        NotifyExecutionModeChanged(optionsChanged: true);
    }

    internal Func<Task<string?>>? PrepareMacroExecutionAutoApply(CancellationToken token)
    {
        if (!CanEditMacro || SelectedMacro is not { } row || _executionDraft == _executionConfirmed) return null;
        var desired = _executionDraft;
        var profile = _getActiveProfile();
        var document = _getDocument?.Invoke();
        return async () =>
        {
            if (!ReferenceEquals(profile, _getActiveProfile()) || !ReferenceEquals(document, _getDocument?.Invoke()) ||
                !ReferenceEquals(row, SelectedMacro) || !CanEditMacro || !BeginMacroOperation())
                return AppStrings.Text("SettingAutoApplyCancelled");
            try
            {
                var candidate = MacroDocumentService.Clone(row.Definition);
                SetExecution(candidate, desired);
                if (MacroValidationError(candidate) is { } error)
                {
                    _executionDraft = _executionConfirmed;
                    NotifyExecutionModeChanged(optionsChanged: true);
                    return error;
                }

                var copies = (document?.Profiles.Values.SelectMany(item => item.Macros) ?? [])
                    .Concat(document?.MacroLibrary ?? []).Concat(profile.Macros)
                    .Where(macro => macro.Id == row.Id).Distinct().ToArray();
                var backups = copies.Select(MacroDocumentService.Clone).ToArray();
                var wasDirty = _dirtyMacroIds.Contains(row.Id);
                // Stop using the mutable live definitions while their shared settings are being saved.
                _macroRuntime.UpdateMacros(profile.Macros.Concat(SystemShortcuts)
                    .Select(macro => OpenSynapse.Windows.Macros.RazerKeypadMacroMigration.ForRuntime(MacroDocumentService.Clone(macro))));
                foreach (var macro in copies) SetExecution(macro, desired);
                MarkMacroDirty(row);
                if (!await TrySaveMacroProfileAsync(token, prepareDirtyMacros: false))
                {
                    for (var index = 0; index < copies.Length; index++)
                    {
                        var target = copies[index];
                        var backup = backups[index];
                        target.DefaultTriggerMode = backup.DefaultTriggerMode;
                        target.PlaybackMode = backup.PlaybackMode;
                        target.RepeatCount = backup.RepeatCount;
                        target.Trigger = backup.Trigger;
                        target.AdditionalTriggers = backup.AdditionalTriggers;
                    }
                    if (document is not null) MacroLibrary.NormalizeOnSave(document);
                    RestoreMacroDirtyState(row.Id, wasDirty);
                    _executionDraft = _executionConfirmed;
                    row.Refresh();
                    NotifyExecutionModeChanged(optionsChanged: true);
                    RefreshMacroRuntime();
                    var saveError = StatusText;
                    StatusText = string.Empty;
                    return saveError;
                }

                _executionDraft = _executionConfirmed = desired;
                if (_macroDrafts.TryGetValue(row.Id, out var draft))
                {
                    SetExecution(draft.Row.Definition, desired);
                    SetExecution(draft.Baseline, desired);
                    draft.Row.Refresh();
                }
                row.Refresh();
                NotifyExecutionModeChanged(optionsChanged: true);
                RefreshMacroRuntime();
                StatusText = string.Empty;
                return null;
            }
            finally { EndMacroOperation(); }
        };
    }

    private static void SetExecution(MacroDefinition macro,
        (MacroTriggerMode Trigger, MacroPlaybackMode Playback, int Repeat) settings)
    {
        macro.DefaultTriggerMode = settings.Trigger;
        macro.PlaybackMode = settings.Playback;
        macro.RepeatCount = settings.Playback == MacroPlaybackMode.Repeat ? settings.Repeat : 1;
        foreach (var trigger in macro.AllTriggers)
        {
            trigger.Mode = settings.Trigger;
            trigger.PlaybackMode = null;
            trigger.RepeatCount = null;
        }
    }

    private MacroPlaybackMode[] PlaybackModes => MacroTriggerMode switch
    {
        MacroTriggerMode.Toggle => OnceRepeatOrContinuous,
        MacroTriggerMode.HoldRepeat => ContinuousOnly,
        _ => OnceOrRepeat,
    };

    private static (MacroPlaybackPlan Plan, MacroPlaybackMode Playback) BuildDurationPlan(
        MacroDefinition definition, IReadOnlyDictionary<string, MacroDefinition> macros)
    {
        var playback = definition.EffectivePlaybackMode(definition.Trigger);
        return (MacroPlaybackPlan.Build(definition, macros, playback,
            definition.EffectiveRepeatCount(definition.Trigger)), playback);
    }

    private void NotifyExecutionModeChanged(bool optionsChanged = false)
    {
        _notifyingExecutionMode = true;
        try
        {
            OnPropertyChanged(nameof(MacroTriggerMode));
            OnPropertyChanged(nameof(MacroTriggerModeIndex));
            if (optionsChanged) OnPropertyChanged(nameof(MacroExecutionOptions));
            OnPropertyChanged(nameof(MacroExecutionModeIndex));
            OnPropertyChanged(nameof(MacroExecutionModeVisibility));
            OnPropertyChanged(nameof(MacroExecutionRepeatCount));
            OnPropertyChanged(nameof(MacroExecutionRepeatVisibility));
            OnPropertyChanged(nameof(MacroExecutionSummary));
            OnPropertyChanged(nameof(MacroTotalDurationText));
        }
        finally { _notifyingExecutionMode = false; }
    }
}
