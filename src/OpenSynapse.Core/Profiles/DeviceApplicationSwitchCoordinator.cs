using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Core.Profiles;

public sealed record DeviceApplicationSwitchDevice(
    DeviceBindingKey Binding,
    DeviceDescriptor Descriptor);

public sealed record DeviceApplicationSwitchChange(
    DeviceBindingKey Device,
    string ProfileName,
    string? RuleId)
{
    public PowerSourceKind? PowerSource { get; init; }
}

/// <summary>Computes one target per physical device; callers own the device write gate.</summary>
public sealed class DeviceApplicationSwitchCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<DeviceBindingKey, DeviceApplicationSwitchState> _states = new();

    public IReadOnlyDictionary<string, DeviceApplicationSwitchState> States
    {
        get
        {
            lock (_gate)
            {
                return _states.ToDictionary(
                    pair => pair.Key.ProfileKey(),
                    pair => Snapshot(pair.Value),
                    StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Returns a detached copy of one device's state for input-thread readers.</summary>
    public DeviceApplicationSwitchState? GetState(DeviceBindingKey device)
    {
        lock (_gate)
        {
            return _states.TryGetValue(device, out var state) ? Snapshot(state) : null;
        }
    }

    // Until a foreground rule has been restored, ordinary replay must leave its devices alone.
    public IReadOnlySet<DeviceBindingKey> GetAppliedRuleBindings(ProfileDocument profiles)
    {
        lock (_gate)
        {
            return _states.Where(pair => pair.Value.ActiveRuleId is not null &&
                    pair.Value.AppliedProfileName is { } applied && profiles.Profiles.ContainsKey(applied))
                .Select(pair => pair.Key).ToHashSet();
        }
    }

    public IReadOnlyList<DeviceApplicationSwitchChange> Update(
        DeviceApplicationRuleDocument rules,
        IReadOnlyList<DeviceApplicationSwitchDevice> connected,
        ProfileDocument profiles,
        string? executablePath,
        bool manualChange = false,
        bool foregroundChanged = false,
        PowerSourceKind? powerSource = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(connected);
        ArgumentNullException.ThrowIfNull(profiles);
        lock (_gate)
        {
            return UpdateLocked(rules, connected, profiles, executablePath, manualChange, foregroundChanged, powerSource);
        }
    }

    private IReadOnlyList<DeviceApplicationSwitchChange> UpdateLocked(
        DeviceApplicationRuleDocument rules,
        IReadOnlyList<DeviceApplicationSwitchDevice> connected,
        ProfileDocument profiles,
        string? executablePath,
        bool manualChange,
        bool foregroundChanged,
        PowerSourceKind? powerSource)
    {
        var online = connected.Select(device => device.Binding).ToHashSet();
        var changes = new List<DeviceApplicationSwitchChange>();

        foreach (var (key, state) in _states)
        {
            if (!online.Contains(key))
            {
                state.ActiveRuleId = null;
                state.AppliedProfileName = null;
                state.AppliedPowerSource = null;
                state.FallbackProfileName = null;
                state.HasManualOverride = false;
                state.Status = DeviceApplicationSwitchStatus.DeviceOffline;
            }
        }

        if (!rules.Enabled)
        {
            foreach (var state in _states.Values)
            {
                state.ActiveRuleId = null;
                state.AppliedProfileName = null;
                state.AppliedPowerSource = null;
                state.FallbackProfileName = null;
                state.HasManualOverride = false;
                state.Status = DeviceApplicationSwitchStatus.Suspended;
            }
            return changes;
        }

        if (online.Count == 0) return changes;
        var rule = DeviceApplicationRuleCatalog.FindForExecutable(rules, executablePath);
        foreach (var device in connected)
        {
            if (!online.Remove(device.Binding)) continue;
            var state = StateLocked(device.Binding);
            if (manualChange && state.ActiveRuleId is not null)
            {
                state.HasManualOverride = true;
            }
            else if (foregroundChanged)
            {
                state.HasManualOverride = false;
            }

            string? target;
            string? ruleId;
            if (state.HasManualOverride)
            {
                target = null;
                ruleId = state.ActiveRuleId;
                state.Status = DeviceApplicationSwitchStatus.Applied;
            }
            else if (rule is not null)
            {
                target = rule.ProfileName;
                ruleId = rule.Id;
                if (state.ActiveRuleId is null)
                {
                    state.FallbackProfileName = profiles.ActiveProfileName;
                }
                state.Status = profiles.Profiles.ContainsKey(target)
                    ? DeviceApplicationSwitchStatus.WaitingForApplication
                    : DeviceApplicationSwitchStatus.ProfileMissing;
            }
            else if (state.ActiveRuleId is not null)
            {
                target = ResolveFallback(profiles, state.FallbackProfileName);
                ruleId = null;
                state.Status = DeviceApplicationSwitchStatus.Restored;
                if (target is null)
                {
                    state.Status = DeviceApplicationSwitchStatus.ProfileMissing;
                }
            }
            else
            {
                state.Status = DeviceApplicationSwitchStatus.Idle;
                continue;
            }

            if (target is not null &&
                StringComparer.OrdinalIgnoreCase.Equals(state.AppliedProfileName, target) &&
                state.AppliedPowerSource == powerSource)
            {
                if (ruleId is not null)
                {
                    // Two foreground applications can share a profile while only one owns lighting.
                    state.ActiveRuleId = ruleId;
                    state.Status = DeviceApplicationSwitchStatus.Applied;
                }
                else if (state.ActiveRuleId is not null)
                {
                    state.ActiveRuleId = null;
                    state.FallbackProfileName = null;
                    state.Status = DeviceApplicationSwitchStatus.Restored;
                }
                continue;
            }
            if (target is null)
            {
                continue;
            }

            if (state.Status == DeviceApplicationSwitchStatus.WaitingForApplication ||
                state.Status == DeviceApplicationSwitchStatus.Restored)
            {
                changes.Add(new(device.Binding, target, ruleId) { PowerSource = powerSource });
            }
        }
        return changes;
    }

    public void Complete(DeviceApplicationSwitchChange change, bool succeeded) =>
        Complete(change.Device, change.ProfileName, change.RuleId, succeeded, change.PowerSource);

    public void Complete(DeviceBindingKey device, string profileName, string? ruleId, bool succeeded,
        PowerSourceKind? powerSource = null)
    {
        lock (_gate)
        {
            var state = StateLocked(device);
            if (!succeeded)
            {
                state.Status = DeviceApplicationSwitchStatus.ApplyFailed;
                // A partial write invalidates even the previously applied profile.
                state.AppliedProfileName = null;
                state.AppliedPowerSource = null;
                // A failed rule apply is still owned by that rule; otherwise the next
                // pass would hand lighting back while the game is still foreground.
                if (ruleId is not null) state.ActiveRuleId = ruleId;
                return;
            }

            state.AppliedProfileName = profileName;
            state.AppliedPowerSource = powerSource;
            state.ActiveRuleId = ruleId;
            if (ruleId is null)
            {
                state.FallbackProfileName = null;
                state.Status = DeviceApplicationSwitchStatus.Restored;
            }
            else
            {
                state.Status = DeviceApplicationSwitchStatus.Applied;
            }
        }
    }

    public void MarkManualOverride(DeviceBindingKey device)
    {
        lock (_gate) StateLocked(device).HasManualOverride = true;
    }

    public void MarkManualOverrides(IEnumerable<DeviceBindingKey> devices)
    {
        lock (_gate)
        {
            foreach (var device in devices)
                if (_states.TryGetValue(device, out var state) && state.ActiveRuleId is not null)
                    state.HasManualOverride = true;
        }
    }

    private DeviceApplicationSwitchState StateLocked(DeviceBindingKey device)
    {
        if (!_states.TryGetValue(device, out var state))
        {
            _states[device] = state = new DeviceApplicationSwitchState();
        }
        return state;
    }

    private static DeviceApplicationSwitchState Snapshot(DeviceApplicationSwitchState state) => new()
    {
        ActiveRuleId = state.ActiveRuleId,
        FallbackProfileName = state.FallbackProfileName,
        HasManualOverride = state.HasManualOverride,
        Status = state.Status,
        AppliedProfileName = state.AppliedProfileName,
        AppliedPowerSource = state.AppliedPowerSource,
    };

    private static string? ResolveFallback(ProfileDocument profiles, string? fallback)
    {
        if (fallback is not null && profiles.Profiles.ContainsKey(fallback))
        {
            return fallback;
        }

        if (profiles.Profiles.ContainsKey(profiles.ActiveProfileName))
        {
            return profiles.ActiveProfileName;
        }

        return profiles.Profiles.Keys.FirstOrDefault();
    }
}
