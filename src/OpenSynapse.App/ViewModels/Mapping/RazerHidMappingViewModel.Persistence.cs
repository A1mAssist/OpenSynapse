using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    internal async Task<IReadOnlyList<ButtonMappingProfile>> ReadProfileSnapshotAsync(
        IReadOnlyList<byte> modes, CancellationToken cancellationToken)
    {
        var mappings = new List<ButtonMappingProfile>();
        await _transport.RunInMappingModeAsync(async token =>
        {
            foreach (var mode in modes)
            {
                var ids = await ReadButtonIdsAsync(mode, token).ConfigureAwait(true);
                if (ids.Length == 0) throw new IOException("The device returned no mapping buttons to preserve.");
                var actuations = await ReadOptionalActuationsAsync(ids, token).ConfigureAwait(true);
                IReadOnlyDictionary<byte, RazerMappingAssignment>? preloaded = null;
                try
                {
                    preloaded = await _transport.GetAssignmentsAsync(
                        ids.Where(id => !IsFixedSideKey(_productId, id)).ToArray(), mode, token).ConfigureAwait(true);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _log?.Invoke($"mapping snapshot batch read failed: {exception.Message}");
                }
                foreach (var id in ids)
                {
                    if (IsFixedSideKey(_productId, id)) continue;
                    var assignment = preloaded?.TryGetValue(id, out var batched) == true
                        ? batched
                        : await _transport.GetAssignmentAsync(id, mode, token).ConfigureAwait(true);
                    mappings.Add(ToProfileMapping(id, mode, assignment with
                    {
                        Actuation = assignment.Actuation ?? (actuations.TryGetValue(id, out var value) ? value : (RazerAnalogActuation?)null),
                    }));
                }
            }
        }, cancellationToken).ConfigureAwait(true);
        return mappings;
    }

    internal ButtonMappingProfile ToProfileMapping(byte buttonId, byte mode, RazerMappingAssignment assignment)
    {
        var decoded = UsesHostMappingTransaction
            ? RazerHidMappingActions.Decode(assignment.FunctionId, assignment.Data)
            : _catalog is RazerViperMappingActionCatalog
                ? null
                : _catalog.Decode(assignment.FunctionId, assignment.Data);
        if (UsesHostWindowsChords &&
            decoded?.Group == RazerHidMappingGroup.WindowsShortcut &&
            assignment.FunctionId == RazerHidMappingFunctions.KeyCode &&
            RazerHidMappingActions.DecodeKeyboardKey(
                assignment.FunctionId, assignment.Data) is { } keyboardDecoded)
        {
            decoded = keyboardDecoded;
        }
        var mapping = RazerHidMappingActions.ToProfileMapping(
            buttonId, mode, assignment.FunctionId, assignment.Data, decoded);
        mapping.AnalogActuationThreshold = assignment.Actuation?.Press;
        mapping.AnalogReleaseThreshold = assignment.Actuation?.Release;
        if (RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(_productId))
        {
            mapping.Extra ??= new Dictionary<string, string>(StringComparer.Ordinal);
            mapping.Extra[RazerHuntsmanV3ProKeys.ProfileKeyIdMarker] =
                RazerHuntsmanV3ProKeys.ProfileFirmwareKeyIds;
        }
        return mapping;
    }

    private sealed record AssignmentBackup(
        RazerHidMappingRowViewModel Row,
        RazerMappingAssignment Assignment);

    private async Task RestoreAssignmentsAsync(IReadOnlyList<AssignmentBackup> backups)
    {
        foreach (var backup in backups.Reverse())
        {
            // One slow key must not cancel restoration of every remaining key.
            using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                Task RestoreAsync(CancellationToken ct) => _transport.SetAssignmentAsync(
                    backup.Row.ButtonId,
                    Mode,
                    backup.Assignment.FunctionId,
                    backup.Assignment.Data,
                    ct);
                if (UsesPresetPointer && _editorSlot is { } slot)
                    await _transport.RunInMappingProfileAsync(slot, RestoreAsync, restore.Token).ConfigureAwait(true);
                else await RestoreAsync(restore.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (IsExpected(exception) ||
                                               exception is OperationCanceledException)
            {
                _log?.Invoke(
                    $"mapping button {backup.Row.ButtonId} restore failed: {exception.Message}");
            }
        }
    }

    private async Task PersistMappingProfileAsync(CancellationToken cancellationToken, bool requireComplete = false)
    {
        var rows = HasDedicatedMacroKeys && !requireComplete ? EditedRows : Rows;
        var mappings = new List<ButtonMappingProfile>(Rows.Count);
        var actuations = await ReadOptionalActuationsAsync(rows.Select(row => row.ButtonId).ToArray(), cancellationToken)
            .ConfigureAwait(true);
        foreach (var row in rows)
        {
            if (IsFixedSideKey(_productId, row.ButtonId) || IsReservedKeyboardKey(row.ButtonId, Mode)) continue;
            try
            {
                var assignment = await _transport.GetAssignmentAsync(
                    row.ButtonId, Mode, cancellationToken).ConfigureAwait(true);
                // Native rzudd records stay with their original owner; never replay them as host actions.
                if (UsesLegacyMouseSoftwareMapping &&
                    assignment.FunctionId == RazerLegacyMouseMappingProtocol.PreservedNativeFunction) continue;
                if (_catalog is RazerLegacyMouseMappingActionCatalog legacy &&
                    !legacy.IsSupportedAction(assignment.FunctionId, assignment.Data))
                    throw new NotSupportedException(AppStrings.Text(
                        "RazerHidMappingUnsupportedAction"));
                mappings.Add(ToProfileMapping(row.ButtonId, Mode, assignment with
                {
                    Actuation = assignment.Actuation ?? (actuations.TryGetValue(row.ButtonId, out var value) ? value : row.Actuation),
                }));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _log?.Invoke(
                    $"mapping button {row.ButtonId} profile snapshot failed: {exception.Message}");
                if (requireComplete || UsesHostMappingTransaction || HasDedicatedMacroKeys || IsJoroFn && _editedKeys.Contains(row.ButtonId))
                {
                    throw;
                }
            }
        }

        if (mappings.Count > 0 || UsesLegacyMouseSoftwareMapping)
        {
            await _mappingProfileSaver!(mappings, cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> ReadOptionalActuationsAsync(
        IReadOnlyList<byte> buttons, CancellationToken cancellationToken)
    {
        try { return await _transport.GetActuationsAsync(buttons, cancellationToken).ConfigureAwait(true); }
        catch (Exception exception) when (IsExpected(exception))
        {
            // An optional analog read must not block existing mapping saves.
            _log?.Invoke($"mapping actuation snapshot unavailable: {exception.Message}");
            return new Dictionary<byte, RazerAnalogActuation>();
        }
    }
}
