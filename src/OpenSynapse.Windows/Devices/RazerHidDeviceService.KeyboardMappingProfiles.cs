using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public async Task SaveKeyboardMappingProfileAsync(
        RazerHidDeviceConnection connection, byte profileId,
        IReadOnlyList<ButtonMappingProfile> mappings,
        Func<CancellationToken, Task>? saveProfileAsync = null,
        CancellationToken cancellationToken = default)
    {
        var context = SynchronizationContext.Current;
        RequireReady(connection);
        if (connection.Definition.Category != DeviceCategory.Keyboard || UsesHostKeypadMapping(connection) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingRead) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingWrite))
            throw new NotSupportedException("This keyboard cannot save mappings to an onboard profile.");
        if (profileId == 0 || mappings.Count == 0)
            throw new ArgumentException("An onboard profile and saved mappings are required.");
        var assignments = mappings.Select(mapping =>
        {
            var copy = mapping.Clone();
            if (copy.FunctionId is not { } function ||
                !RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(connection.Definition.ProductId,
                    copy.ButtonId, copy.Extra, out var button))
                throw new InvalidDataException("The saved mapping has no supported firmware assignment.");
            RazerAnalogActuation? actuation = null;
            if (copy.AnalogActuationThreshold is { } press && copy.AnalogReleaseThreshold is { } release)
            {
                if (!IsAnalogMappingKey(connection.Definition.ProductId, button))
                    throw new InvalidDataException("The saved key does not support an analog actuation point.");
                actuation = new(press, release);
                RazerAnalogActuationCatalog.Validate(connection.Definition.ProductId, actuation.Value);
            }
            return new RazerHidButtonAssignment(button, copy.Mode ?? 0, function, copy.FunctionData?.ToArray() ?? [])
                { Actuation = actuation };
        }).ToArray();
        if (assignments.DistinctBy(item => (item.Mode, item.ButtonId)).Count() != assignments.Length)
            throw new InvalidDataException("The saved mappings contain duplicate keys.");

        await RunExclusiveAsync(connection, async token =>
        {
            var ids = await GetOnboardProfileIdsAsync(connection, token).ConfigureAwait(false);
            if (ids is null || !ids.Contains(profileId))
                throw new InvalidOperationException("The selected onboard profile could not be confirmed.");
            var previous = await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
            if (previous == 0 || !ids.Contains(previous))
                throw new InvalidOperationException("The original onboard profile could not be confirmed.");
            try
            {
                if (previous != profileId)
                    await SetActiveOnboardProfileIdAsync(connection, profileId, token).ConfigureAwait(false);
                if (await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false) != profileId)
                    throw new InvalidOperationException("The keyboard did not select the requested onboard profile.");
                await RunMappingModeSessionAsync(connection, async mappingToken =>
                {
                    var actuations = await GetMappingActuationsAsync(connection,
                        assignments.Where(item => item.Actuation.HasValue).Select(item => item.ButtonId).ToArray(),
                        mappingToken).ConfigureAwait(false);
                    var backups = new List<RazerHidButtonAssignment>();
                    foreach (var item in assignments)
                    {
                        var backup = await GetButtonAssignmentAsync(connection, item.ButtonId, item.Mode, mappingToken)
                            .ConfigureAwait(false);
                        var expectedButton = RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
                            connection.Definition.ProductId, item.ButtonId, out var dial) ? dial : item.ButtonId;
                        if (backup.ButtonId != expectedButton || backup.Mode != item.Mode)
                            throw new InvalidDataException("The keyboard returned a different key or layer to back up.");
                        backup = backup with { ButtonId = item.ButtonId };
                        if (item.Actuation.HasValue)
                            backup = backup with { Actuation = UsesAnalogKeyAssignments(connection)
                                ? new(backup.ThresholdL, backup.ThresholdH)
                                : actuations.TryGetValue(item.ButtonId, out var band) ? band
                                : throw new InvalidDataException("The original actuation point could not be read.") };
                        backups.Add(backup);
                    }
                    var attempted = new List<(RazerHidButtonAssignment Backup, bool Action, bool Actuation)>();
                    try
                    {
                        for (var index = 0; index < assignments.Length; index++)
                        {
                            var item = assignments[index];
                            var backup = backups[index];
                            var actionChanged = backup.FunctionId != item.FunctionId || !backup.Data.SequenceEqual(item.Data);
                            var actuationChanged = item.Actuation.HasValue && backup.Actuation != item.Actuation;
                            if (!actionChanged && !actuationChanged) continue;
                            // A write may reach firmware even when its acknowledgement is lost.
                            attempted.Add((backup, actionChanged, actuationChanged));
                            if (actionChanged)
                                await SetButtonAssignmentAsync(connection, item.ButtonId, item.Mode,
                                    item.FunctionId, item.Data, mappingToken).ConfigureAwait(false);
                            if (actuationChanged)
                                await SetMappingActuationAsync(connection, item.ButtonId, item.Mode,
                                    item.Actuation!.Value, mappingToken).ConfigureAwait(false);
                        }
                        if (saveProfileAsync is not null)
                            await RunOnContextAsync(context, () => saveProfileAsync(mappingToken)).ConfigureAwait(false);
                    }
                    catch (Exception failure)
                    {
                        var failures = new List<Exception> { failure };
                        foreach (var attempt in attempted.AsEnumerable().Reverse())
                        {
                            var backup = attempt.Backup;
                            using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            if (attempt.Action)
                            {
                                try
                                {
                                    await SetButtonAssignmentAsync(connection, backup.ButtonId, backup.Mode,
                                        backup.FunctionId, backup.Data, rollback.Token).ConfigureAwait(false);
                                }
                                catch (Exception restoreFailure) { failures.Add(restoreFailure); }
                            }
                            if (attempt.Actuation)
                            {
                                try
                                {
                                    await SetMappingActuationAsync(connection, backup.ButtonId, backup.Mode,
                                        backup.Actuation!.Value, rollback.Token).ConfigureAwait(false);
                                }
                                catch (Exception restoreFailure) { failures.Add(restoreFailure); }
                            }
                        }
                        if (failures.Count > 1)
                            throw new IOException("The onboard mapping failed and could not be completely restored.",
                                new AggregateException(failures));
                        throw;
                    }
                }, token, forWrite: true).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                if (previous != profileId)
                {
                    using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        await SetActiveOnboardProfileIdAsync(connection, previous, restore.Token).ConfigureAwait(false);
                        if (await GetActiveOnboardProfileIdAsync(connection, restore.Token).ConfigureAwait(false) != previous)
                            throw new IOException("The original onboard profile could not be restored.");
                    }
                    catch (Exception restoreFailure)
                    {
                        throw new IOException("The onboard mapping failed and the original profile could not be restored.",
                            new AggregateException(failure, restoreFailure));
                    }
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}
