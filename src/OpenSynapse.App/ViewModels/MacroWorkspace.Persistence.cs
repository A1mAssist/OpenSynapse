using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    internal async Task<bool> CommitMacroEditsBeforeProfileSwitchAsync(
        CancellationToken cancellationToken = default)
    {
        StopMacroPlaybackForProfileSwitch();
        if (!CanManageMacros) return false;
        if (IsMacroCountdown)
        {
            CancelMacroCountdown();
        }

        if (IsMacroRecording &&
            !await StopMacroRecordingAsync(cancellationToken))
        {
            return false;
        }

        if (HasMacroDraftChanges &&
            (ResolveMacroDraftChangesAsync is null || !await ResolveMacroDraftChangesAsync()))
            return false;
        return _dirtyMacroIds.Count == 0 ||
            await SaveMacroChangesCoreAsync(forceSelected: false, cancellationToken);
    }

    public async Task SaveSelectedMacroAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedMacro is null || !CanManageMacros)
        {
            return;
        }

        CancelMacroStepCapture();
        if (HasMacroDraftChanges && !await SaveMacroDraftsAsync(cancellationToken)) return;
        if (_dirtyMacroIds.Count == 0)
        {
            StatusText = AppStrings.Text("MacroSaved");
            return;
        }
        if (!await SaveMacroChangesCoreAsync(forceSelected: true, cancellationToken))
        {
            return;
        }

        StatusText = AppStrings.Text("MacroSaved");
    }

    public async Task SaveMacroEnabledAsync(
        MacroRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_pendingEnableToggle is not { } edit || !ReferenceEquals(edit.Row, row)) return;
        _pendingEnableToggle = null;
        var enabled = row.Enabled;
        void Rollback()
        {
            row.Definition.Enabled = !enabled;
            RestoreMacroDirtyState(row.Id, edit.WasDirty);
            row.Refresh();
        }
        if (IsMacroRecording || IsMacroCountdown || !BeginMacroOperation())
        {
            Rollback();
            return;
        }
        try
        {
            if (!await SaveMacroChangesCoreAsync(forceSelected: false, cancellationToken))
            {
                Rollback();
                return;
            }

            StatusText = AppStrings.Text("MacroSaved");
        }
        finally
        {
            EndMacroOperation();
        }
    }

    public async Task<bool> SaveMacroChangesOnCloseAsync(
        CancellationToken cancellationToken = default)
    {
        if (!HasUnsavedMacroChanges)
        {
            return true;
        }

        if (!await SaveMacroDraftsAsync(cancellationToken)) return false;
        return await SaveMacroChangesCoreAsync(forceSelected: false, cancellationToken);
    }

    private async Task<bool> SaveMacroChangesCoreAsync(
        bool forceSelected,
        CancellationToken cancellationToken)
    {
        var rows = Items
            .Where(row => _dirtyMacroIds.Contains(row.Id) ||
                (forceSelected && ReferenceEquals(row, SelectedMacro)))
            .Distinct()
            .ToList();
        if (rows.Count == 0)
        {
            return true;
        }

        if (!PrepareMacrosForSave(rows))
        {
            return false;
        }

        if (!await TrySaveMacroProfileAsync(cancellationToken, prepareDirtyMacros: false))
        {
            return false;
        }

        foreach (var row in rows)
        {
            row.Refresh();
        }

        if (SelectedMacro is not null)
        {
            RefreshMacroSteps(selectStep: SelectedStep?.Step);
        }

        PublishMacroChanges();
        return true;
    }

    public async Task ExportSelectedMacroAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (SelectedMacro is not { } selected)
        {
            return;
        }

        if (!ValidateMacroTree(selected.Definition))
        {
            StatusText = AppStrings.Text("MacroStepIncomplete");
            return;
        }

        if (!ValidateMacroReferences(selected.Definition))
        {
            StatusText = AppStrings.Text("MacroReferenceInvalid");
            return;
        }

        try
        {
            await MacroDocumentService.ExportAsync(
                selected.Definition,
                ActiveMacroMap(),
                filePath,
                cancellationToken);
            StatusText = AppStrings.FormatText(
                "MacroExported",
                Path.GetFileName(filePath));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or
                InvalidDataException or InvalidOperationException)
        {
            StatusText = AppStrings.FormatText("MacroExportFailed", exception.Message);
        }
    }

    public Task ImportMacroAsync(string filePath, CancellationToken cancellationToken = default) =>
        RunMacroOperationAsync(() => ImportMacroCoreAsync(filePath, cancellationToken));

    private async Task ImportMacroCoreAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var fileName = Path.GetFileName(filePath);
        StatusText = AppStrings.FormatText("MacroImporting", fileName);
        IReadOnlyList<MacroDefinition> imported;
        try
        {
            imported = await MacroDocumentService.ImportAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText = AppStrings.FormatText("MacroImportFailed", fileName, exception.Message);
            return;
        }

        var profile = _getActiveProfile();
        if (profile.Macros.Count + imported.Count > 64)
        {
            StatusText = AppStrings.Text("MacroCountLimit");
            return;
        }

        MacroDocumentService.PrepareImported(
            imported,
            () => Guid.NewGuid().ToString("N"),
            AppStrings.Text("MacroImportedName"));

        // Imported commands run with the user's privileges. Keep the whole
        // bundle trigger-disabled until the user reviews and enables it; an
        // imported reference must not execute a command through a sibling.
        var importedCommands = imported.Any(macro =>
            MacroStepTree.Enumerate(macro.Steps)
                .Any(step => step.Kind == MacroStepKind.RunCommand));
        if (importedCommands)
        {
            foreach (var macro in imported)
            {
                macro.Enabled = false;
            }
        }

        var importedRows = new List<MacroRowViewModel>(imported.Count);
        foreach (var macro in imported)
        {
            profile.Macros.Add(macro);
            var row = CreateMacroRow(macro);
            Items.Add(row);
            importedRows.Add(row);
            MarkMacroDirtyId(macro.Id);
        }

        var importedIds = imported.Select(macro => macro.Id).ToArray();
        if (imported.Any(macro => !ValidateMacroTree(macro)))
        {
            StatusText = AppStrings.Text("MacroStepIncomplete");
            RollbackImportedMacros(profile, importedIds, importedRows);
            return;
        }

        if (imported.Any(macro => !ValidateMacroReferences(macro)))
        {
            StatusText = AppStrings.Text("MacroReferenceInvalid");
            RollbackImportedMacros(profile, importedIds, importedRows);
            return;
        }

        foreach (var macro in imported)
        {
            foreach (var trigger in macro.AllTriggers)
            {
                if (PlaybackShortcutConflict(trigger.Input) is { } shortcutError)
                {
                    StatusText = shortcutError;
                    RollbackImportedMacros(profile, importedIds, importedRows);
                    return;
                }
                if (FindTriggerConflict(macro, trigger) is { } conflict)
                {
                    StatusText = AppStrings.FormatText("MacroTriggerConflict", conflict.Name);
                    RollbackImportedMacros(profile, importedIds, importedRows);
                    return;
                }
            }
        }

        // Imported macros were validated above. An unrelated unfinished draft
        // must not roll back the whole import.
        if (!await TrySaveMacroProfileAsync(cancellationToken, prepareDirtyMacros: false))
        {
            RollbackImportedMacros(profile, importedIds, importedRows);
            return;
        }

        var firstRow = importedRows.FirstOrDefault();
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        if (firstRow is not null)
        {
            SelectedMacro = firstRow;
        }
        PublishMacroChanges();
        _diagnosticLog.TryWrite("macro", $"import completed ids={string.Join(',', importedIds)}");
        StatusText = importedCommands
            ? AppStrings.FormatText("LightingStudioImportIssuesTitle", imported.Count)
            : imported.Count == 1
                ? AppStrings.Text("MacroImported")
                : AppStrings.FormatText("MacroBundleImported", imported.Count);
    }

    private void RollbackImportedMacros(
        ProfileDefinition profile,
        IReadOnlyList<string> macroIds,
        IReadOnlyList<MacroRowViewModel> rows)
    {
        var ids = macroIds.ToHashSet(StringComparer.Ordinal);
        foreach (var id in ids) RemoveNewMacro(profile, id);
        foreach (var row in rows)
        {
            Items.Remove(row);
        }

        if (SelectedMacro is { } selected && rows.Contains(selected))
        {
            SelectedMacro = Items.FirstOrDefault();
        }

        foreach (var id in ids)
        {
            _dirtyMacroIds.Remove(id);
        }

        OnPropertyChanged(nameof(HasUnsavedMacroChanges));
        OnPropertyChanged(nameof(MacroUnsavedVisibility));
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
    }

    private void RemoveNewMacro(ProfileDefinition profile, string macroId)
    {
        // Normalization can seed other profiles before persistence fails.
        if (_getDocument?.Invoke() is { } document) MacroLibrary.Remove(document, macroId);
        profile.Macros.RemoveAll(macro => macro.Id == macroId);
    }

    private async Task<bool> TrySaveMacroProfileAsync(
        CancellationToken cancellationToken,
        bool prepareDirtyMacros = true)
    {
        if (prepareDirtyMacros)
        {
            var dirtyRows = Items
                .Where(row => _dirtyMacroIds.Contains(row.Id))
                .ToList();
            if (!PrepareMacrosForSave(dirtyRows))
            {
                _diagnosticLog.TryWrite("macro", $"Macro validation failed: {StatusText}");
                return false;
            }
        }

        // Only clear the dirty flags that existed when this save started. A
        // field edit made while the file is being written must stay dirty.
        var dirtyAtStart = _dirtyMacroIds.ToDictionary(
            id => id,
            GetMacroEditVersion,
            StringComparer.Ordinal);
        try
        {
            await _macroSaveGate.WaitAsync(cancellationToken);
            try
            {
                if (!await _saveProfileAsync(cancellationToken))
                {
                    StatusText = AppStrings.Text("MacroSaveFailed");
                    _diagnosticLog.TryWrite("macro", "Profile persistence rejected the macro save.");
                    return false;
                }
            }
            finally
            {
                _macroSaveGate.Release();
            }

            MarkMacroChangesSaved(dirtyAtStart);
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = AppStrings.Text("MacroSaveFailed");
            _diagnosticLog.TryWrite("macro", "Macro save was canceled.");
            return false;
        }
        catch (Exception exception)
        {
            StatusText = AppStrings.FormatText("MacroRuntimeError", exception.Message);
            _diagnosticLog.TryWrite("macro", $"Macro save failed: {exception}");
            return false;
        }
    }

    private bool PrepareMacrosForSave(IReadOnlyList<MacroRowViewModel> rows,
        IReadOnlyDictionary<string, MacroDefinition>? macros = null)
    {
        foreach (var row in rows)
        {
            if (MacroValidationError(row.Definition, macros) is { } error)
            {
                StatusText = error;
                return false;
            }

            row.Definition.ApplySafeDefaults();
            EnsureMacroName(row);
            row.Refresh();
            if (FindTriggerConflict(row) is { } conflict)
            {
                StatusText = AppStrings.FormatText("MacroTriggerConflict", conflict.Name);
                return false;
            }
        }

        return true;
    }

    private string? MacroValidationError(MacroDefinition macro,
        IReadOnlyDictionary<string, MacroDefinition>? macros = null) =>
        MacroValidator.Validate(macro, macros ?? ActiveMacroMap()) switch
        {
            MacroValidationFailure.StepIncomplete => AppStrings.Text("MacroStepIncomplete"),
            MacroValidationFailure.ReferenceInvalid => AppStrings.Text("MacroReferenceInvalid"),
            MacroValidationFailure.HoldRequiresSinglePlayback => AppStrings.Text("MacroHoldRequiresSinglePlayback"),
            _ => null,
        };

    private bool ValidateMacroTree(MacroDefinition macro) =>
        MacroValidator.ValidateTree(macro);

    private bool ValidateMacroReferences(MacroDefinition macro) =>
        MacroValidator.ValidateReferences(macro, ActiveMacroMap());

    private IReadOnlyDictionary<string, MacroDefinition> ActiveMacroMap() =>
        MacroDocumentService.IndexById(_getActiveProfile().Macros);

    private void EnsureMacroName(MacroRowViewModel row)
    {
        if (!string.IsNullOrWhiteSpace(row.Definition.Name))
        {
            row.Definition.Name = row.Definition.Name.Trim();
            return;
        }

        row.Definition.Name = AppStrings.FormatText(
            "MacroDefaultName",
            Math.Max(1, Items.IndexOf(row) + 1));
    }

    public void MarkMacroDirty() => MarkMacroDirty(SelectedMacro);

    public void MarkMacroDirty(MacroRowViewModel? row)
    {
        if (row is not null)
        {
            if (_macroDrafts.TryGetValue(row.Id, out var draft) && ReferenceEquals(draft.Row, row))
            {
                _macroEditVersions[row.Id] = unchecked(GetMacroEditVersion(row.Id) + 1);
                _dirtyMacroDraftIds.Add(row.Id);
                NotifyMacroDirtyChanged();
                return;
            }
            MarkMacroDirtyId(row.Id);
        }
    }

    private void RestoreMacroDirtyState(string macroId, bool wasDirty)
    {
        if (wasDirty)
        {
            MarkMacroDirtyId(macroId);
            return;
        }

        if (_dirtyMacroIds.Remove(macroId))
        {
            OnPropertyChanged(nameof(HasUnsavedMacroChanges));
            OnPropertyChanged(nameof(MacroUnsavedVisibility));
        }
    }

    private long GetMacroEditVersion(string macroId) =>
        _macroEditVersions.GetValueOrDefault(macroId);

    private void MarkMacroDirtyId(string macroId)
    {
        // Bump on every edit, including edits made while a save is in flight.
        _macroEditVersions[macroId] = unchecked(GetMacroEditVersion(macroId) + 1);
        if (!_dirtyMacroIds.Add(macroId))
        {
            return;
        }

        OnPropertyChanged(nameof(HasUnsavedMacroChanges));
        OnPropertyChanged(nameof(MacroUnsavedVisibility));
    }

    private void MarkMacroChangesSaved(IReadOnlyDictionary<string, long> savedVersions)
    {
        var changed = false;
        foreach (var (id, savedVersion) in savedVersions)
        {
            if (GetMacroEditVersion(id) == savedVersion)
            {
                changed |= _dirtyMacroIds.Remove(id);
            }
        }

        if (!changed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasUnsavedMacroChanges));
        OnPropertyChanged(nameof(MacroUnsavedVisibility));
    }
}
