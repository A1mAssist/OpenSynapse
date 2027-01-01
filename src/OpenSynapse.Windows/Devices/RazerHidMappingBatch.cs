using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// The caller owns the mapping mode and transaction; the batch never takes a second lock.
internal static class RazerHidMappingBatch
{
    internal static async Task<IReadOnlyList<ProfileSettingApplyResult>> ApplyAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection,
        IReadOnlyList<RazerHidButtonAssignment> assignments, Func<CancellationToken, Task> checkTarget,
        RazerKeyboardMappingTransaction? transaction, bool continueOnFailure, CancellationToken token)
    {
        var results = new List<ProfileSettingApplyResult>();
        await checkTarget(token).ConfigureAwait(false);
        var current = await ReadCurrentAssignmentsAsync(service, connection,
            assignments.Select(item => (item.Mode, item.ButtonId)).ToArray(), token).ConfigureAwait(false);
        var bands = await ReadCurrentActuationsAsync(service, connection,
            assignments.Where(item => item.Actuation.HasValue).Select(item => item.ButtonId).ToArray(),
            token).ConfigureAwait(false);
        var prepared = new List<(RazerHidButtonAssignment Item, RazerHidButtonAssignment Backup)>();
        // A rollback-capable batch must have every backup before its first write.
        foreach (var source in assignments)
        {
            try
            {
                var item = source with { Data = RazerHidMappingProtocol.PrepareAssignmentData(
                    connection.Definition.Category == DeviceCategory.Mouse, source.FunctionId,
                    RazerHidMappingActions.NormalizeKeyData(source.FunctionId, source.Data, connection.Definition.ProductId))
                    ?? throw new InvalidDataException("The mouse media key is missing its second usage byte.") };
                var backup = current.TryGetValue((item.Mode, item.ButtonId), out var preloaded) ? preloaded :
                    await service.GetButtonAssignmentAsync(connection, item.ButtonId, item.Mode, token).ConfigureAwait(false);
                RazerKeyboardMappingTransaction.ValidateBackup(connection, item.ButtonId, item.Mode, backup);
                if (item.Actuation.HasValue)
                {
                    RazerAnalogActuation? band = RazerHidDeviceService.UsesAnalogKeyAssignments(connection)
                        ? new(backup.ThresholdL, backup.ThresholdH)
                        : bands.TryGetValue(item.ButtonId, out var actual) ? actual : null;
                    if (transaction is not null && band is null)
                        throw new InvalidDataException("The original actuation point could not be read.");
                    backup = backup with { Actuation = band };
                }
                prepared.Add((item, backup));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                if (!continueOnFailure) throw;
                results.Add(new($"mapping.{source.Mode}.{source.ButtonId}", ProfileSettingApplyStatus.Failed, error.Message));
                if (transaction is not null) return results;
            }
        }
        foreach (var (item, backup) in prepared)
        {
            var key = $"mapping.{item.Mode}.{item.ButtonId}";
            try
            {
                await checkTarget(token).ConfigureAwait(false);
                var actionChanged = backup.FunctionId != item.FunctionId || !backup.Data.SequenceEqual(item.Data);
                var actuationChanged = item.Actuation.HasValue && item.Actuation != backup.Actuation;
                if (actionChanged || actuationChanged)
                    transaction?.Record(item.ButtonId, item.Mode, backup, actionChanged, actuationChanged ? backup.Actuation : null);
                if (actionChanged)
                    await service.SetButtonAssignmentAsync(connection, item.ButtonId, item.Mode,
                        item.FunctionId, item.Data, token).ConfigureAwait(false);
                if (actuationChanged)
                {
                    await checkTarget(token).ConfigureAwait(false);
                    await service.SetMappingActuationAsync(connection, item.ButtonId, item.Mode, item.Actuation!.Value, token)
                        .ConfigureAwait(false);
                }
                await checkTarget(token).ConfigureAwait(false);
                results.Add(new(key, ProfileSettingApplyStatus.Applied) { Changed = actionChanged || actuationChanged });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                if (!continueOnFailure) throw;
                results.Add(new(key, ProfileSettingApplyStatus.Failed, error.Message));
                if (transaction is not null) return results;
            }
        }
        return results;
    }

    private static async Task<Dictionary<(byte Mode, byte ButtonId), RazerHidButtonAssignment>> ReadCurrentAssignmentsAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection, IReadOnlyList<(byte Mode, byte ButtonId)> requested, CancellationToken token)
    {
        var assignments = new Dictionary<(byte Mode, byte ButtonId), RazerHidButtonAssignment>();
        foreach (var group in requested.GroupBy(item => item.Mode))
        {
            try
            {
                var batch = await service.GetButtonAssignmentsAsync(connection, group.Select(item => item.ButtonId).Distinct().ToArray(),
                    group.Key, token).ConfigureAwait(false);
                if (batch is null) continue;
                foreach (var (buttonId, assignment) in batch) assignments[(group.Key, buttonId)] = assignment;
            }
            catch (Exception error) when (IsMappingBatchReadFailure(error))
            {
                // Batch reads are optional; back up missing keys individually.
            }
        }
        return assignments;
    }

    private static async Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> ReadCurrentActuationsAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection, IReadOnlyList<byte> buttons, CancellationToken token)
    {
        if (buttons.Count == 0) return new Dictionary<byte, RazerAnalogActuation>();
        try
        {
            return await service.GetMappingActuationsAsync(connection, buttons.Distinct().ToArray(), token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsMappingBatchReadFailure(error))
        {
            return new Dictionary<byte, RazerAnalogActuation>();
        }
    }

    private static bool IsMappingBatchReadFailure(Exception error) =>
        error is RazerDeviceTimeoutException or RazerCommandRejectedException or RazerReportMismatchException or
            NotSupportedException or InvalidOperationException or IOException;
}
