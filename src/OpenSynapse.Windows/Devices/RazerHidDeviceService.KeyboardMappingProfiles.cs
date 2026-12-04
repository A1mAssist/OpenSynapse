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
            return new RazerHidButtonAssignment(button, copy.Mode ?? 0, function, copy.FunctionData?.ToArray() ?? []);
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
                    var backups = new List<RazerHidButtonAssignment>();
                    foreach (var item in assignments)
                    {
                        var backup = await GetButtonAssignmentAsync(connection, item.ButtonId, item.Mode, mappingToken)
                            .ConfigureAwait(false);
                        var expectedButton = RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
                            connection.Definition.ProductId, item.ButtonId, out var dial) ? dial : item.ButtonId;
                        if (backup.ButtonId != expectedButton || backup.Mode != item.Mode)
                            throw new InvalidDataException("The keyboard returned a different key or layer to back up.");
                        backups.Add(backup with { ButtonId = item.ButtonId });
                    }
                    var attempted = new List<RazerHidButtonAssignment>();
                    try
                    {
                        for (var index = 0; index < assignments.Length; index++)
                        {
                            var item = assignments[index];
                            var backup = backups[index];
                            if (backup.FunctionId == item.FunctionId && backup.Data.SequenceEqual(item.Data)) continue;
                            // A write may reach firmware even when its acknowledgement is lost.
                            attempted.Add(backup);
                            await SetButtonAssignmentAsync(connection, item.ButtonId, item.Mode,
                                item.FunctionId, item.Data, mappingToken).ConfigureAwait(false);
                        }
                        if (saveProfileAsync is not null)
                            await RunOnContextAsync(context, () => saveProfileAsync(mappingToken)).ConfigureAwait(false);
                    }
                    catch (Exception failure)
                    {
                        var failures = new List<Exception> { failure };
                        foreach (var backup in attempted.AsEnumerable().Reverse())
                        {
                            using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            try
                            {
                                await SetButtonAssignmentAsync(connection, backup.ButtonId, backup.Mode,
                                    backup.FunctionId, backup.Data, rollback.Token).ConfigureAwait(false);
                            }
                            catch (Exception restoreFailure) { failures.Add(restoreFailure); }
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
