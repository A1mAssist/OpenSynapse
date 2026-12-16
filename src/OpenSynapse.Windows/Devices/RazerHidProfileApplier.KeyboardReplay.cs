using System.Collections.Concurrent;
using System.Text.Json;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    private sealed record KeyboardMappingReplay(string? DevicePath, string Settings,
        (long Epoch, long Revision, long LinkGeneration) Version);
    private readonly ConcurrentDictionary<string, KeyboardMappingReplay> _keyboardMappingReplays =
        new(StringComparer.OrdinalIgnoreCase);

    private static string KeyboardMappingSettings(KeyboardProfileSettings profile) => JsonSerializer.Serialize(new
    {
        profile.MappingOnboardProfileId,
        profile.ButtonMappings,
        profile.GamepadRemapEnabled,
    });

    private async Task<bool> KeyboardMappingsUnchangedAsync(
        RazerHidDeviceConnection connection, KeyboardProfileSettings profile, CancellationToken token)
    {
        if (RazerHidDeviceService.UsesHostKeypadMapping(connection) ||
            !_keyboardMappingReplays.TryGetValue(connection.InstanceId, out var previous)) return false;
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
                    profile.MappingOnboardProfileId;
            // The slot query can itself be the first successful command after wireless wake.
            return sameSlot && version == _service.KeyboardMappingRevision(connection);
        }
        catch
        {
            _keyboardMappingReplays.TryRemove(connection.InstanceId, out _);
            throw;
        }
    }

    private void RememberKeyboardMappings(RazerHidDeviceConnection connection, KeyboardProfileSettings profile,
        IReadOnlyList<ProfileSettingApplyResult> results)
    {
        var mappings = results.Where(item => item.Key == "mapping" ||
            item.Key.StartsWith("mapping.", StringComparison.Ordinal) || item.Key == "keyboard.gamepad-remap").ToArray();
        if (mappings.Length == 0 || mappings.Any(item => item.Status != ProfileSettingApplyStatus.Applied))
        {
            _keyboardMappingReplays.TryRemove(connection.InstanceId, out _);
            return;
        }
        _keyboardMappingReplays[connection.InstanceId] =
            new(connection.DevicePath, KeyboardMappingSettings(profile), _service.KeyboardMappingRevision(connection));
    }
}
