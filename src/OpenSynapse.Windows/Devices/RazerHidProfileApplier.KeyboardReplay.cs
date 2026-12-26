using System.Collections.Concurrent;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    internal sealed class KeyboardReplayDeferredException : Exception;
    internal static readonly ProfileSettingApplyResult KeyboardDeferred =
        new("mapping.deferred", ProfileSettingApplyStatus.Skipped) { Changed = false };
    internal Func<bool> KeyboardBusy { get; init; } = () =>
        WindowsFullscreenState.IsFullscreen() || PhysicalInputTracker.KeyboardBusy;

    internal static bool HasMappingSettings(KeyboardProfileSettings keyboard) =>
        keyboard.ButtonMappings is { Count: > 0 } || keyboard.MappingOnboardProfileId.HasValue ||
        keyboard.AnalogKeyEnabled.HasValue || keyboard.ModTapEnabled.HasValue || keyboard.SnapTapEnabled.HasValue;

    internal bool DeferKeyboard(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Keyboard &&
        !connection.UsesHostKeyboard && RazerHidDeviceService.RequiresMappingDriverMode(connection) && KeyboardBusy();

    internal void CheckKeyboardInput(RazerHidDeviceConnection connection)
    {
        if (DeferKeyboard(connection)) throw new KeyboardReplayDeferredException();
    }

    private sealed record KeyboardMappingReplay(string? DevicePath, string Settings, int? Slot,
        (long Epoch, long Revision, long LinkGeneration) Version, ProfileSettingApplyResult? Failure);
    private readonly ConcurrentDictionary<string, KeyboardMappingReplay> _keyboardMappingReplays =
        new(StringComparer.OrdinalIgnoreCase);

    private static string KeyboardMappingSettings(KeyboardProfileSettings profile) => JsonSerializer.Serialize(new
    {
        profile.MappingOnboardProfileId,
        profile.ButtonMappings,
        profile.GamepadRemapEnabled,
    });

    // The caller has pinned the preset. A partial normal-mode read cannot prove
    // equality; the actual write still takes fresh assignment backups.
    private async Task<bool> AssignmentsMatchAsync(RazerHidDeviceConnection connection,
        List<RazerHidButtonAssignment> assignments, CancellationToken token)
    {
        foreach (var layer in assignments.GroupBy(item => item.Mode))
        {
            var current = await _service.GetButtonAssignmentsCoreAsync(connection,
                layer.Select(item => item.ButtonId).ToArray(), layer.Key, token, probeOnly: true).ConfigureAwait(false);
            if (layer.Any(item => !current.TryGetValue(item.ButtonId, out var actual) ||
                actual.FunctionId != item.FunctionId || !actual.Data.SequenceEqual(item.Data))) return false;
        }
        return true;
    }

    private async Task<bool> KeyboardMappingsUnchangedAsync(
        RazerHidDeviceConnection connection,
        KeyboardProfileSettings profile,
        IReadOnlyDictionary<string, DeviceSettingValue>? extras,
        List<ProfileSettingApplyResult> results,
        CancellationToken token)
    {
        if (RazerHidDeviceService.UsesHostKeypadMapping(connection))
        {
            if (!RazerKeypadKeymapProfiles.SupportsKeymaps(connection.Definition.ProductId)) return false;
            var target = RazerKeypadKeymapProfiles.FromSettings(
                profile, extras, connection.Definition.ProductId);
            if (target is null) return true;
            var current = await _service.GetKeypadKeymapSetAsync(connection, token).ConfigureAwait(false);
            return SameKeymapSet(current, target);
        }
        if (!_keyboardMappingReplays.TryGetValue(connection.InstanceId, out var previous)) return false;
        var version = _service.KeyboardMappingRevision(connection);
        if (previous.Version != version ||
            !StringComparer.OrdinalIgnoreCase.Equals(previous.DevicePath, connection.DevicePath) ||
            previous.Settings != KeyboardMappingSettings(profile)) return false;

        // This query is safe in normal mode. A physical profile-key change still needs
        // a replay even though the software profile and its mapping table did not change.
        try
        {
            var sameSlot = !RazerHidDeviceService.SupportsKeyboardMappingSlots(connection) ||
                await _service.GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false) ==
                    previous.Slot;
            // The slot query can itself be the first successful command after wireless wake.
            if (!sameSlot || version != _service.KeyboardMappingRevision(connection)) return false;
            if (previous.Failure is not null) results.Add(previous.Failure);
            return true;
        }
        catch
        {
            _keyboardMappingReplays.TryRemove(connection.InstanceId, out _);
            throw;
        }
    }

    private void RememberKeyboardMappings(RazerHidDeviceConnection connection, KeyboardProfileSettings profile,
        IReadOnlyList<ProfileSettingApplyResult> results, byte? restoredSlot = null)
    {
        // Only suppress a failed mode session after rollback. Normal-mode probes can safely retry.
        var failure = restoredSlot.HasValue && RazerHidDeviceService.RequiresMappingDriverMode(connection)
            ? results.LastOrDefault(item => MappingFailed(item) && item.Changed) : null;
        // The old entry was removed before attempting this replay.
        if (failure is null && !KeyboardMappingsApplied(results)) return;
        _keyboardMappingReplays[connection.InstanceId] =
            new(connection.DevicePath, KeyboardMappingSettings(profile), restoredSlot ?? profile.MappingOnboardProfileId,
                _service.KeyboardMappingRevision(connection),
                failure is null ? null : failure with { Changed = false });
    }

    private static bool KeyboardMappingsApplied(IReadOnlyList<ProfileSettingApplyResult> results)
    {
        var mappingResults = results.Where(item => item.Key == "mapping" ||
            item.Key.StartsWith("mapping.", StringComparison.Ordinal)).ToArray();
        // Unsupported optional controls or saved keys absent from this model's firmware
        // table are deterministic. Replaying mappings cannot fix them and must not throw
        // away a successful replay cache, or every refresh re-enters driver mode.
        var requiredMappingNotApplied = mappingResults.Any(item =>
            (item.Key is "mapping" or "mapping.onboard-profile" or "mapping.deferred") &&
            item.Status != ProfileSettingApplyStatus.Applied);
        return mappingResults.Length > 0 && !results.Any(MappingFailed) && !requiredMappingNotApplied;
    }

    private static bool SameKeymapSet(RazerKeypadKeymapSet left, RazerKeypadKeymapSet right)
    {
        if (!string.Equals(left.ActiveKeymapId, right.ActiveKeymapId, StringComparison.Ordinal) ||
            left.Keymaps.Count != right.Keymaps.Count) return false;
        for (var index = 0; index < left.Keymaps.Count; index++)
        {
            var a = left.Keymaps[index];
            var b = right.Keymaps[index];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
            var leftAssignments = a.Assignments.ToDictionary(item => (item.ButtonId, item.Mode));
            var rightAssignments = b.Assignments.ToDictionary(item => (item.ButtonId, item.Mode));
            if (leftAssignments.Count != rightAssignments.Count) return false;
            foreach (var (key, assignment) in leftAssignments)
            {
                if (!rightAssignments.TryGetValue(key, out var other) ||
                    assignment.FunctionId != other.FunctionId ||
                    assignment.Actuation != other.Actuation ||
                    !assignment.Data.SequenceEqual(other.Data)) return false;
            }
        }
        return true;
    }
}
