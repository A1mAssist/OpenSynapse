namespace OpenSynapse.Core.Profiles;

/// <summary>Successful restores are remembered for the Windows logon, including app restarts.</summary>
public sealed class KeyboardMappingStartupPolicy(
    Func<MachineSettings> getSettings,
    Func<CancellationToken, Task<bool>> saveSettingsAsync,
    string? logonId)
{
    private readonly Dictionary<string, int> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public bool IsStartupOnly(string instanceId) =>
        getSettings().RazerHidKeyboardStartupMappingDevices.Contains(instanceId);

    public bool TryBegin(string instanceId)
    {
        var settings = getSettings();
        if (!settings.RazerHidKeyboardStartupMappingDevices.Contains(instanceId)) return true;
        if (string.IsNullOrWhiteSpace(logonId) ||
            settings.RazerHidKeyboardMappingLogons.GetValueOrDefault(instanceId) == logonId) return false;
        lock (_attempts)
        {
            var attempts = _attempts.GetValueOrDefault(instanceId);
            if (attempts >= 3) return false;
            _attempts[instanceId] = attempts + 1;
            return true;
        }
    }

    public Task SetStartupOnlyAsync(string instanceId, bool enabled, CancellationToken token = default) =>
        SaveAsync(instanceId, enabled, token);

    public Task MarkAppliedAsync(string instanceId, CancellationToken token = default) =>
        SaveAsync(instanceId, null, token);

    private async Task SaveAsync(string instanceId, bool? enabled, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        await _saveGate.WaitAsync(token);
        try
        {
            var settings = getSettings();
            if (enabled is null && !IsStartupOnly(instanceId)) return;
            if (enabled != false && string.IsNullOrWhiteSpace(logonId))
                throw new InvalidOperationException("The current Windows logon could not be identified.");
            var previousDevices = settings.RazerHidKeyboardStartupMappingDevices;
            var previousLogons = settings.RazerHidKeyboardMappingLogons;
            var devices = new HashSet<string>(previousDevices, StringComparer.OrdinalIgnoreCase);
            var logons = new Dictionary<string, string>(previousLogons, StringComparer.OrdinalIgnoreCase);
            if (enabled == false)
            {
                devices.Remove(instanceId);
                logons.Remove(instanceId);
            }
            else
            {
                devices.Add(instanceId);
                // Enabling the option takes effect next logon; it must not overwrite a live edit.
                logons[instanceId] = logonId!;
            }
            settings.RazerHidKeyboardStartupMappingDevices = devices;
            settings.RazerHidKeyboardMappingLogons = logons;
            var saved = false;
            try
            {
                saved = await saveSettingsAsync(token);
                if (!saved) throw new IOException("The keyboard mapping startup preference could not be saved.");
                lock (_attempts) _attempts.Remove(instanceId);
            }
            finally
            {
                if (!saved)
                {
                    settings.RazerHidKeyboardStartupMappingDevices = previousDevices;
                    settings.RazerHidKeyboardMappingLogons = previousLogons;
                }
            }
        }
        finally { _saveGate.Release(); }
    }
}
