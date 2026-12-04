using OpenSynapse.Core.Profiles;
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
                foreach (var id in ids)
                {
                    var assignment = await _transport.GetAssignmentAsync(id, mode, token).ConfigureAwait(true);
                    mappings.Add(ToProfileMapping(id, mode, assignment));
                }
            }
        }, cancellationToken).ConfigureAwait(true);
        return mappings;
    }

    private ButtonMappingProfile ToProfileMapping(byte buttonId, byte mode, RazerMappingAssignment assignment)
    {
        var decoded = UsesHostMappingTransaction
            ? RazerHidMappingActions.Decode(assignment.FunctionId, assignment.Data)
            : _catalog is RazerViperMappingActionCatalog
                ? null
                : _catalog.Decode(assignment.FunctionId, assignment.Data);
        var mapping = RazerHidMappingActions.ToProfileMapping(
            buttonId, mode, assignment.FunctionId, assignment.Data, decoded);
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
                await _transport.SetAssignmentAsync(
                    backup.Row.ButtonId,
                    Mode,
                    backup.Assignment.FunctionId,
                    backup.Assignment.Data,
                    restore.Token).ConfigureAwait(true);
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
        var mappings = new List<ButtonMappingProfile>(Rows.Count);
        foreach (var row in Rows)
        {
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
                mappings.Add(ToProfileMapping(row.ButtonId, Mode, assignment));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _log?.Invoke(
                    $"mapping button {row.ButtonId} profile snapshot failed: {exception.Message}");
                if (requireComplete || UsesHostMappingTransaction)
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
}
