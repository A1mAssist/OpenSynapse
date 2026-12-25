using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    internal void RefreshMacroState()
    {
        StopMacroPlaybackForProfileSwitch();
        CancelMacroStepCapture();
        CancelMacroPlaybackShortcutCapture();
        CancelMacroCountdown();
        CancelMacroPlaybackCountdown();
        if (IsMacroRecording)
        {
            FinishRecordingTake();
        }

        var selectedId = SelectedMacro?.Id;
        Items.Clear();
        foreach (var macro in _getActiveProfile().Macros)
        {
            Items.Add(CreateMacroRow(macro));
        }
        foreach (var id in _macroDrafts.Keys.Where(id => !Items.Any(row => row.Id == id) || !_dirtyMacroDraftIds.Contains(id)).ToArray())
        {
            _macroDrafts.Remove(id);
            _dirtyMacroDraftIds.Remove(id);
        }
        NotifyMacroDirtyChanged();

        SelectedMacro = Items.FirstOrDefault(row =>
                StringComparer.Ordinal.Equals(row.Id, selectedId))
            ?? Items.FirstOrDefault();
        RefreshMacroRuntime();
        if (SelectedMacro is null)
        {
            StatusText = AppStrings.Text("MacroStatusIdle");
        }
        OnPropertyChanged(nameof(MacroEditorVisibility));
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        NotifySelectedMacroChanged();
    }

    public Task CaptureMacroPlaybackStartShortcutAsync(CancellationToken cancellationToken = default) =>
        CaptureMacroPlaybackShortcutAsync(isStart: true, cancellationToken);

    public Task CaptureMacroPlaybackStopShortcutAsync(CancellationToken cancellationToken = default) =>
        CaptureMacroPlaybackShortcutAsync(isStart: false, cancellationToken);

    public async Task ClearMacroPlaybackStartShortcutAsync(CancellationToken cancellationToken = default)
    {
        CancelMacroPlaybackShortcutCapture();
        if (await SetMacroPlaybackShortcutAsync(isStart: true, input: null, cancellationToken))
        {
            StatusText = AppStrings.Text("MacroPlaybackStartShortcutCleared");
        }
    }

    public async Task ClearMacroPlaybackStopShortcutAsync(CancellationToken cancellationToken = default)
    {
        CancelMacroPlaybackShortcutCapture();
        if (await SetMacroPlaybackShortcutAsync(isStart: false, input: null, cancellationToken))
        {
            StatusText = AppStrings.Text("MacroPlaybackStopShortcutCleared");
        }
    }

    private async Task CaptureMacroPlaybackShortcutAsync(
        bool isStart,
        CancellationToken cancellationToken)
    {
        if (IsMacroRecording || IsMacroCountdown)
        {
            StatusText = AppStrings.Text("MacroRecording");
            return;
        }

        if (_macroPlaybackShortcutCaptureCancellation is not null)
        {
            _macroPlaybackShortcutCaptureCancellation.Cancel();
            return;
        }

        CancelMacroStepCapture();
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _macroPlaybackShortcutCaptureCancellation = capture;
        StatusText = AppStrings.Text("MacroPlaybackShortcutCapturePrompt");
        try
        {
            var trigger = await _macroRuntime.CaptureNextTriggerAsync(
                allowModifierCombo: false,
                allowNagaSideButton: false,
                cancellationToken: capture.Token);
            if (trigger is null)
            {
                StatusText = AppStrings.Text("MacroCaptureCanceled");
                return;
            }

            if (!await SetMacroPlaybackShortcutAsync(
                    isStart,
                    trigger.Input.Clone(),
                    cancellationToken))
            {
                return;
            }

            StatusText = AppStrings.FormatText(
                isStart
                    ? "MacroPlaybackStartShortcutCaptured"
                    : "MacroPlaybackStopShortcutCaptured",
                MacroRowViewModel.DescribeInput(trigger.Input));
        }
        catch (OperationCanceledException)
        {
            StatusText = AppStrings.Text("MacroCaptureCanceled");
        }
        finally
        {
            if (ReferenceEquals(_macroPlaybackShortcutCaptureCancellation, capture))
            {
                _macroPlaybackShortcutCaptureCancellation = null;
            }
        }
    }

    private async Task<bool> SetMacroPlaybackShortcutAsync(
        bool isStart,
        MacroInput? input,
        CancellationToken cancellationToken)
    {
        if (input is not null &&
            (input.IsModifierKey ||
             input.Kind == MacroInputKind.MouseWheel ||
             !input.IsValid(allowPrimaryMouseButton: false, allowWheel: false)))
        {
            // Wheel and modifier inputs are valid macro triggers but cannot be
            // a playback shortcut; do not save a value the runtime drops.
            StatusText = AppStrings.Text("MacroPlaybackShortcutCapturePrompt");
            return false;
        }

        if (input is not null && FindShortcutConflict(input) is { } conflict)
        {
            StatusText = AppStrings.FormatText("MacroTriggerConflict", conflict.Name);
            return false;
        }

        var shortcuts = _getActiveProfile().Shortcuts;
        var previous = isStart ? shortcuts.MacroPlaybackStart : shortcuts.MacroPlaybackStop;
        if (isStart)
        {
            shortcuts.MacroPlaybackStart = input;
        }
        else
        {
            shortcuts.MacroPlaybackStop = input;
        }

        if (!await TrySaveMacroProfileAsync(cancellationToken))
        {
            if (isStart) shortcuts.MacroPlaybackStart = previous;
            else shortcuts.MacroPlaybackStop = previous;
            return false;
        }

        RefreshMacroRuntime();
        return true;
    }

    public void CancelMacroPlaybackShortcutCapture()
    {
        _macroPlaybackShortcutCaptureCancellation?.Cancel();
        _macroPlaybackShortcutCaptureCancellation = null;
    }

    private MacroDefinition? FindTriggerConflict(MacroRowViewModel current) =>
        current.Definition.AllTriggers
            .Select(trigger => FindTriggerConflict(current.Definition, trigger))
            .FirstOrDefault(conflict => conflict is not null);

    private MacroDefinition? FindTriggerConflict(
        MacroDefinition macro,
        MacroTrigger trigger, IEnumerable<MacroDefinition>? library = null)
    {
        foreach (var other in library ?? TriggerConflictMacros())
        {
            if (StringComparer.Ordinal.Equals(other.Id, macro.Id))
            {
                continue;
            }

            if (other.AllTriggers.Any(otherTrigger => SameTriggerBinding(otherTrigger, trigger)))
            {
                return other;
            }
        }

        return null;
    }

    private MacroDefinition? FindShortcutConflict(MacroInput input) =>
        TriggerConflictMacros().FirstOrDefault(macro =>
            macro.AllTriggers.Any(trigger => trigger.Input.Matches(input)));

    private IEnumerable<MacroDefinition> TriggerConflictMacros() =>
        Items.Select(row => row.Definition).Concat(SystemShortcuts);

    private static bool SameTriggerBinding(MacroTrigger left, MacroTrigger right) =>
        left.Input.Matches(right.Input) &&
        left.Modifiers == right.Modifiers &&
        left.HyperShiftLayer == right.HyperShiftLayer &&
        StringComparer.Ordinal.Equals(left.DeviceId, right.DeviceId) &&
        StringComparer.Ordinal.Equals(left.ControlId, right.ControlId);
}
