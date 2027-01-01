using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    private sealed record MacroDraft(MacroRowViewModel Row, MacroDefinition Baseline);
    private readonly Dictionary<string, MacroDraft> _macroDrafts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyMacroDraftIds = new(StringComparer.Ordinal);
    private bool _macroOperationPending;

    public bool CanManageMacros => !_macroOperationPending;
    public bool HasMacroDraftChanges => _dirtyMacroDraftIds.Count > 0;
    internal Func<Task<bool>>? ResolveMacroDraftChangesAsync { get; set; }

    public MacroRowViewModel? EditableMacro => SelectedMacro is { } selected ? GetMacroDraft(selected).Row : null;

    private MacroDraft GetMacroDraft(MacroRowViewModel selected)
    {
        if (_macroDrafts.TryGetValue(selected.Id, out var existing)) return existing;
        var row = new MacroRowViewModel(MacroDocumentService.Clone(selected.Definition));
        row.DefinitionChanged += (_, _) => OnMacroRowDefinitionChanged(row);
        var draft = new MacroDraft(row, MacroDocumentService.Clone(selected.Definition));
        _macroDrafts.Add(selected.Id, draft);
        return draft;
    }

    public void DiscardMacroDrafts()
    {
        _macroDrafts.Clear();
        _dirtyMacroDraftIds.Clear();
        OnPropertyChanged(nameof(EditableMacro));
        NotifyMacroDirtyChanged();
        RefreshMacroSteps();
        StatusText = string.Empty;
    }

    private void NotifyMacroDirtyChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedMacroChanges));
        OnPropertyChanged(nameof(HasMacroDraftChanges));
        OnPropertyChanged(nameof(MacroUnsavedVisibility));
    }

    internal bool BeginMacroOperation()
    {
        if (_macroOperationPending || _macroSaveGate.CurrentCount == 0) return false;
        _macroOperationPending = true;
        NotifyMacroOperationChanged();
        return true;
    }

    internal void EndMacroOperation()
    {
        _macroOperationPending = false;
        NotifyMacroOperationChanged();
    }

    private void NotifyMacroOperationChanged()
    {
        OnPropertyChanged(nameof(CanManageMacros));
        OnPropertyChanged(nameof(CanEditMacro));
        OnPropertyChanged(nameof(CanEditMacroStep));
        OnPropertyChanged(nameof(CanPlayMacro));
        OnPropertyChanged(nameof(CanStartMacroRecording));
    }

    private async Task RunMacroOperationAsync(Func<Task> operation)
    {
        if (!BeginMacroOperation()) return;
        try { await operation(); }
        catch (OperationCanceledException) { StatusText = AppStrings.Text("MacroOperationCanceled"); }
        catch (Exception exception)
        {
            StatusText = AppStrings.FormatText("MacroRuntimeError", exception.Message);
            _diagnosticLog.TryWrite("macro", $"Library operation failed: {exception}");
        }
        finally { EndMacroOperation(); }
    }

    public Task RenameMacroAsync(string macroId, string name, CancellationToken cancellationToken = default) =>
        RunMacroOperationAsync(async () =>
        {
            if (Items.FirstOrDefault(row => row.Id == macroId) is not { } row) return;
            var previous = row.Name;
            var wasDirty = _dirtyMacroIds.Contains(row.Id);
            row.Name = name;
            if (!await TrySaveMacroProfileAsync(cancellationToken))
            {
                row.Name = previous;
                RestoreMacroDirtyState(row.Id, wasDirty);
                if (_getDocument?.Invoke() is { } document) MacroLibrary.NormalizeOnSave(document);
            }
            else
            {
                PublishMacroChanges();
                StatusText = AppStrings.Text("MacroSaved");
            }
        });

    internal async Task<bool> SaveMacroDraftsAsync(CancellationToken cancellationToken = default)
    {
        if (!HasMacroDraftChanges) return true;
        if (!BeginMacroOperation()) return false;
        try
        {
            var pending = _dirtyMacroDraftIds.Select(id => _macroDrafts[id]).ToArray();
            var targets = pending.Select(draft => Items.FirstOrDefault(row => row.Id == draft.Row.Id)).ToArray();
            if (targets.Any(row => row is null))
            {
                StatusText = AppStrings.Text("MacroTriggerMacroMissing");
                return false;
            }

            // Bindings may have changed in the device page while this recording was being edited.
            for (var index = 0; index < pending.Length; index++)
            {
                var current = targets[index]!.Definition;
                var edited = pending[index].Row.Definition;
                edited.Trigger = current.Trigger?.Clone();
                edited.AdditionalTriggers = current.AdditionalTriggers.Select(trigger => trigger.Clone()).ToList();
                edited.SoftwareBinding = current.SoftwareBinding?.Clone();
                edited.DefaultTriggerMode = current.DefaultTriggerMode;
                edited.PlaybackMode = current.PlaybackMode;
                edited.RepeatCount = current.RepeatCount;
            }
            var candidateMacros = MacroDocumentService.IndexById(pending.Select(draft => draft.Row.Definition)
                .Concat(_getActiveProfile().Macros));
            if (!PrepareMacrosForSave(pending.Select(draft => draft.Row).ToArray(), candidateMacros)) return false;

            var previous = targets.Select(row => MacroDocumentService.Clone(row!.Definition)).ToArray();
            var versions = pending.Select(draft => GetMacroEditVersion(draft.Row.Id)).ToArray();
            for (var index = 0; index < pending.Length; index++)
            {
                var draft = pending[index];
                var target = targets[index]!.Definition;
                CopyMacroEditorPayload(draft.Row.Definition, target);
                if (draft.Row.Enabled == draft.Baseline.Enabled) target.Enabled = previous[index].Enabled;
                if (draft.Row.Name == draft.Baseline.Name) target.Name = previous[index].Name;
            }
            if (!await TrySaveMacroProfileAsync(cancellationToken, prepareDirtyMacros: false))
            {
                for (var index = 0; index < targets.Length; index++)
                    CopyMacroEditorPayload(previous[index], targets[index]!.Definition);
                if (_getDocument?.Invoke() is { } document) MacroLibrary.NormalizeOnSave(document);
                return false;
            }

            for (var index = 0; index < pending.Length; index++)
            {
                var draft = pending[index];
                if (GetMacroEditVersion(draft.Row.Id) == versions[index])
                {
                    draft.Row.Definition.Name = targets[index]!.Name;
                    draft.Row.Definition.Enabled = targets[index]!.Enabled;
                    draft.Row.Refresh();
                    _dirtyMacroDraftIds.Remove(draft.Row.Id);
                }
                _macroDrafts[draft.Row.Id] = draft with { Baseline = MacroDocumentService.Clone(targets[index]!.Definition) };
                targets[index]!.Refresh();
            }
            NotifyMacroDirtyChanged();
            PublishMacroChanges();
            StatusText = AppStrings.Text("MacroSaved");
            return true;
        }
        finally { EndMacroOperation(); }
    }

    private static void CopyMacroEditorPayload(MacroDefinition source, MacroDefinition target)
    {
        target.Name = source.Name;
        target.Enabled = source.Enabled;
        target.PlaybackSpeed = source.PlaybackSpeed;
        target.MouseTrackingMode = source.MouseTrackingMode;
        target.Steps = MacroDocumentService.CloneSteps(source.Steps);
    }
}
