using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Macros;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    public async Task<bool> MigrateKeypadMacroTriggersAsync(
        IReadOnlyList<(ushort ProductId, string InstanceId)> connectedDevices, CancellationToken cancellationToken = default)
    {
        await _macroSaveGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        var changed = false;
        try
        {
            var profiles = (_getDocument?.Invoke()?.Profiles.Values ?? Enumerable.Empty<ProfileDefinition>())
                .Append(_getActiveProfile()).Distinct();
            return await RazerKeypadMacroMigration.MigrateDevicesAsync(
                profiles, connectedDevices, async token => changed = await _saveProfileAsync(token),
                cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite("macro", $"keypad trigger migration failed: {exception.Message}");
            return false;
        }
        finally
        {
            _macroSaveGate.Release();
            // Migration also returns true when nothing needed updating.
            if (changed)
            {
                foreach (var row in Items) row.Refresh();
                PublishMacroChanges();
            }
        }
    }

    public Task<KeypadMacroBindingTransaction> BeginKeypadMacroTransactionAsync(CancellationToken cancellationToken) =>
        BeginKeypadMacroTransactionAsync(null, cancellationToken);

    internal async Task<KeypadMacroBindingTransaction> BeginKeypadMacroTransactionAsync(
        Func<ProfileDefinition>? getDeviceProfile, CancellationToken cancellationToken)
    {
        if (!CanManageMacros) throw new InvalidOperationException(AppStrings.Text("MacroLibraryBusy"));
        if (IsMacroRecording || IsMacroCountdown)
            throw new InvalidOperationException(AppStrings.Text("MacroEditBusy"));
        await _macroSaveGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (!CanManageMacros) throw new InvalidOperationException(AppStrings.Text("MacroLibraryBusy"));
            var getProfile = getDeviceProfile ?? _getActiveProfile;
            var profile = getProfile();
            // Application rules can target a different library from the macro page, even with identical macro IDs.
            var scoped = ReferenceEquals(profile, _getActiveProfile()) ? null : profile;
            var snapshots = new Dictionary<string, (MacroDefinition? Macro, MacroBindingSnapshot? State,
                MacroTriggerMode Mode, bool Dirty)>(StringComparer.Ordinal);
            var originalSystemMacros = profile.SystemMacros.ToArray();
            IReadOnlyDictionary<string, long> savedVersions = new Dictionary<string, long>();
            return new KeypadMacroBindingTransaction(
                macroId =>
                {
                    if (!ReferenceEquals(profile, getProfile()))
                        throw new InvalidOperationException(AppStrings.Text("MacroSaveFailed"));
                    if (snapshots.ContainsKey(macroId)) return;
                    var macro = profile.Macros.Concat(profile.SystemMacros).FirstOrDefault(item => item.Id == macroId);
                    snapshots.Add(macroId, (macro, macro is null ? null : new MacroBindingSnapshot(macro),
                        macro?.DefaultTriggerMode ?? default, _dirtyMacroIds.Contains(macroId)));
                },
                (id, input, mode, playback, repeat, layer, binding, token) => TryApplyMacroBindingCoreAsync(
                    id, input, mode, playback, repeat, layer, binding, token, deferSave: true, scoped),
                (id, input, layer, token) => TryClearMacroTriggerCoreAsync(id, input, layer, token, deferSave: true, scoped),
                () =>
                {
                    if (!ReferenceEquals(profile, getProfile()))
                        throw new InvalidOperationException(AppStrings.Text("MacroSaveFailed"));
                    if (scoped is not null)
                    {
                        var library = MacroDocumentService.IndexById(profile.Macros);
                        foreach (var macro in profile.Macros.Where(m => snapshots.ContainsKey(m.Id)))
                            if (MacroValidationError(macro, library) is { } error) throw new InvalidOperationException(error);
                        return;
                    }
                    if (!PrepareMacrosForSave(Items.Where(row => snapshots.ContainsKey(row.Id)).ToArray()))
                        throw new InvalidOperationException(StatusText);
                    savedVersions = snapshots.Keys.Where(_dirtyMacroIds.Contains)
                        .ToDictionary(id => id, GetMacroEditVersion, StringComparer.Ordinal);
                },
                () =>
                {
                    MarkMacroChangesSaved(savedVersions);
                    if (snapshots.Count > 0) PublishMacroChanges();
                    NotifySelectedMacroChanged();
                },
                () =>
                {
                    foreach (var (id, snapshot) in snapshots)
                    {
                        if (snapshot.Macro is { } macro)
                        {
                            snapshot.State!.Restore();
                            macro.DefaultTriggerMode = snapshot.Mode;
                        }
                        if (scoped is not null) continue;
                        RestoreMacroDirtyState(id, snapshot.Dirty);
                        Items.FirstOrDefault(row => row.Id == id)?.Refresh();
                    }
                    profile.SystemMacros.RemoveAll(macro => snapshots.ContainsKey(macro.Id));
                    for (var i = 0; i < originalSystemMacros.Length; i++)
                    {
                        var macro = originalSystemMacros[i];
                        if (snapshots.ContainsKey(macro.Id))
                            profile.SystemMacros.Insert(Math.Min(i, profile.SystemMacros.Count), macro);
                    }
                    NotifySelectedMacroChanged();
                },
                () => _macroSaveGate.Release());
        }
        catch
        {
            _macroSaveGate.Release();
            throw;
        }
    }
}
