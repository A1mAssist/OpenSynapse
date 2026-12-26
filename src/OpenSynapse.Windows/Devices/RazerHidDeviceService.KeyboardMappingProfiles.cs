using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // WinUI dispatcher continuations do not always flow AsyncLocal. Keep this guard
    // on the connection for the lifetime of its exclusive mapping transaction.
    private readonly ConcurrentDictionary<RazerHidDeviceConnection, byte> _requiredMappingSlots = new();

    internal static bool SupportsKeyboardMappingSlots(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Keyboard && !connection.UsesHostKeyboard && !UsesHostKeypadMapping(connection) &&
        connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) &&
        connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite);

    internal async Task<byte> ConfirmKeyboardMappingSlotsAsync(
        RazerHidDeviceConnection connection, int? destination, CancellationToken token, bool writesMappings = true)
    {
        if (!SupportsKeyboardMappingSlots(connection) || destination is < 1 or > byte.MaxValue)
            throw new NotSupportedException("The keyboard cannot select the saved mapping profile.");
        if (writesMappings && (!connection.Capabilities.Contains(RazerHidBackendCapability.MappingRead) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.MappingWrite)))
            throw new NotSupportedException("The keyboard cannot back up and write its mappings.");
        var active = await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
        if (active == 0) throw new InvalidDataException("The current keyboard profile could not be confirmed.");
        if (destination is { } requested && requested != active)
        {
            var ids = await GetOnboardProfileIdsAsync(connection, token).ConfigureAwait(false);
            if (ids is null || !ids.Contains(active) || !ids.Contains((byte)requested))
                throw new InvalidOperationException(
                    $"Could not confirm both keyboard profiles {active} and {requested} on this device.");
        }
        return active;
    }

    internal Task RunInKeyboardMappingSlotAsync(RazerHidDeviceConnection connection, byte slot,
        Func<CancellationToken, Task> action, CancellationToken cancellationToken) =>
        RunExclusiveAsync(connection, async token =>
        {
            if (slot == 0 || !_requiredMappingSlots.TryAdd(connection, slot))
                throw new InvalidOperationException("The keyboard mapping slot is invalid or already in use.");
            try
            {
                await VerifyKeyboardMappingSlotAsync(connection, slot, token).ConfigureAwait(false);
                await action(token).ConfigureAwait(false);
                await VerifyKeyboardMappingSlotAsync(connection, slot, token).ConfigureAwait(false);
            }
            finally { _requiredMappingSlots.TryRemove(connection, out _); }
        }, cancellationToken);

    private async Task VerifyKeyboardMappingSlotAsync(
        RazerHidDeviceConnection connection, byte expected, CancellationToken token)
    {
        var actual = await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
        if (actual != expected)
            throw new InvalidOperationException($"Expected keyboard profile {expected}, but the device reported {actual}.");
    }

    private async Task<byte[]> ReadAssignmentReportAsync(RazerHidDeviceConnection connection,
        RazerHidRequest request, CancellationToken token)
    {
        var response = await ExecuteAsync(connection, request, token).ConfigureAwait(false);
        if (_requiredMappingSlots.TryGetValue(connection, out var slot))
        {
            var args = RazerHidStandardProtocol.Arguments(response, 3);
            // 0x9E uses a class header and has a separate key/layer parser. Only
            // the single-key dialects echo the complete request identity here.
            if (args[0] != slot || args[1] != request.Report[10] || args[2] != request.Report[11])
                throw new InvalidDataException("The keyboard returned a different mapping profile, key or layer.");
        }
        return response;
    }

    public async Task SaveKeyboardMappingProfileAsync(
        RazerHidDeviceConnection connection, byte profileId,
        IReadOnlyList<ButtonMappingProfile> mappings,
        Func<CancellationToken, Task>? saveProfileAsync = null,
        CancellationToken cancellationToken = default)
    {
        var context = SynchronizationContext.Current;
        RequireReady(connection);
        if (!SupportsKeyboardMappingSlots(connection) ||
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
            await using var transaction = new RazerKeyboardMappingTransaction(this, connection, previous);
            await transaction.ApplyAsync(profileId, ct => RunMappingModeSessionAsync(connection, async mappingToken =>
            {
                var actuations = await GetMappingActuationsAsync(connection,
                    assignments.Where(item => item.Actuation.HasValue).Select(item => item.ButtonId).ToArray(),
                    mappingToken).ConfigureAwait(false);
                var backups = new List<RazerHidButtonAssignment>();
                foreach (var item in assignments)
                {
                    var backup = await GetButtonAssignmentAsync(connection, item.ButtonId, item.Mode, mappingToken)
                        .ConfigureAwait(false);
                    RazerKeyboardMappingTransaction.ValidateBackup(connection, item.ButtonId, item.Mode, backup);
                    if (item.Actuation.HasValue)
                        backup = backup with { Actuation = UsesAnalogKeyAssignments(connection)
                            ? new(backup.ThresholdL, backup.ThresholdH)
                            : actuations.TryGetValue(item.ButtonId, out var band) ? band
                            : throw new InvalidDataException("The original actuation point could not be read.") };
                    backups.Add(backup);
                }
                for (var index = 0; index < assignments.Length; index++)
                {
                    var item = assignments[index];
                    var backup = backups[index];
                    var actionChanged = backup.FunctionId != item.FunctionId || !backup.Data.SequenceEqual(item.Data);
                    var actuationChanged = item.Actuation.HasValue && backup.Actuation != item.Actuation;
                    if (!actionChanged && !actuationChanged) continue;
                    transaction.Record(item.ButtonId, item.Mode, backup, actionChanged,
                        actuationChanged ? backup.Actuation : null);
                    if (actionChanged)
                        await SetButtonAssignmentAsync(connection, item.ButtonId, item.Mode,
                            item.FunctionId, item.Data, mappingToken).ConfigureAwait(false);
                    if (actuationChanged)
                        await SetMappingActuationAsync(connection, item.ButtonId, item.Mode,
                            item.Actuation!.Value, mappingToken).ConfigureAwait(false);
                }
            }, ct, forWrite: true), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (connection.Definition.ProductId == RazerAnalogHostOptions.ProductId)
                await transaction.ApplyHostAsync(new KeyboardProfileSettings
                {
                    MappingOnboardProfileId = profileId,
                    ButtonMappings = mappings.ToList(),
                }, token).ConfigureAwait(false);
            if (saveProfileAsync is not null)
                await RunOnContextAsync(context, () => saveProfileAsync(token)).ConfigureAwait(false);
            transaction.Commit();
        }, cancellationToken).ConfigureAwait(false);
    }
}
