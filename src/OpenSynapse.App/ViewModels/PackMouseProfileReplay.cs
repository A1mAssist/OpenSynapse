using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.ViewModels;

/// <summary>Uses the workspace's device gate, foreground rule owner and profile store. Never saves on replay.</summary>
internal sealed class PackMouseProfileReplay(Func<IReadOnlyList<PackMouseEditor>> mice, Func<ProfileDocument> document,
    Func<DeviceBindingKey, string> profileName, Func<PowerSourceKind> currentPower)
{
    private PowerSourceKind? _previousPower;
    private MouseDpiReplayKind _source;
    private readonly HashSet<DeviceBindingKey> _ruleLights = [];

    internal IEnumerable<DeviceApplicationSwitchDevice> RuleDevices => mice()
        .Where(mouse => PackMouseProfileApplier.SupportsReplay(mouse.Session))
        .Select(mouse => new DeviceApplicationSwitchDevice(mouse.Binding, mouse.Device));

    internal void Begin(MouseDpiReplayKind source, PowerSourceKind? previous, PowerSourceKind power, bool resuming)
    {
        _previousPower = previous;
        // GetMouseDpiReplay considers manual DPI overrides only. A rule or a rate-only
        // override can also have changed, even when the ordinary DPI pass says reconnect.
        _source = source is MouseDpiReplayKind.Explicit or MouseDpiReplayKind.Startup ? source :
            resuming ? MouseDpiReplayKind.Wake : previous != power ? MouseDpiReplayKind.Power : source;
    }

    internal async Task<ProfileApplyResult> ApplyLoadedAsync(ProfileApplyResult result, PowerSourceKind power,
        IReadOnlySet<string>? ruleTargets, DeviceApplicationSwitchCoordinator rules, CancellationToken token)
    {
        foreach (var mouse in mice())
        {
            if (!PackMouseProfileApplier.SupportsReplay(mouse.Session) ||
                _source == MouseDpiReplayKind.Startup && mouse.HasUserEdit) continue;
            if (ruleTargets?.Contains(mouse.Binding.InstanceId) == true)
            {
                // Never stage the manual profile before a pending rule. A power change
                // during a settled rule belongs to that rule's profile, not the manual one.
                var state = rules.GetState(mouse.Binding);
                var settled = state is { ActiveRuleId: not null, AppliedProfileName: not null,
                    Status: DeviceApplicationSwitchStatus.Applied };
                if (state?.HasManualOverride != true && _source is not (MouseDpiReplayKind.Reconnect or MouseDpiReplayKind.Wake) &&
                    (_source != MouseDpiReplayKind.Power || !settled)) continue;
            }
            var applied = await ApplyAsync(mouse, profileName(mouse.Binding), power, _source, token);
            if (_source is not (MouseDpiReplayKind.Startup or MouseDpiReplayKind.Reconnect)) mouse.InvalidateEdit();
            if (applied.AppliedCount == 0 && applied.Succeeded) continue;
            result = result with
            {
                AppliedCount = result.AppliedCount + applied.AppliedCount,
                Errors = [.. result.Errors, .. applied.Errors],
            };
        }
        return result;
    }

    internal async Task<bool> ApplyRuleAsync(DeviceApplicationSwitchDevice device, DeviceApplicationSwitchChange change,
        DeviceApplicationSwitchCoordinator rules, List<string> errors, CancellationToken token, bool lighting = false)
    {
        var mouse = mice().SingleOrDefault(item => ReferenceEquals(item.Device, device.Descriptor));
        var applyLight = change.RuleId is null ? _ruleLights.Contains(change.Device) : lighting;
        var result = mouse is null ? ScopeChanged() :
            await ApplyAsync(mouse, change.ProfileName, currentPower(), MouseDpiReplayKind.Rule, token, applyLight);
        if (result.Succeeded && change.RuleId is null) _ruleLights.Remove(change.Device);
        else if (result.Succeeded && lighting) _ruleLights.Add(change.Device);
        errors.AddRange(result.Errors);
        rules.Complete(change.Device, change.ProfileName, change.RuleId, result.Succeeded);
        mouse?.InvalidateEdit();
        return result.Succeeded;
    }

    internal async Task<bool> ApplyManualAsync(PackMouseViewModel row, string name, DeviceApplicationSwitchCoordinator rules,
        DeviceOperationGate gate, CancellationToken token)
    {
        if (row.Editor is not PackMouseEditor mouse) return false;
        var doc = document();
        var selected = doc.Profiles.GetValueOrDefault(name);
        var owner = profileName(mouse.Binding);
        var power = currentPower();
        await gate.WaitAsync(token);
        try
        {
            if (selected is null || !ReferenceEquals(doc, document()) || !ReferenceEquals(selected, doc.Profiles.GetValueOrDefault(name)) ||
                owner != profileName(mouse.Binding) || ProfileDeviceBindings.IsExcluded(selected, mouse.Binding)) return false;
            var result = await ApplyAsync(mouse, name, power, MouseDpiReplayKind.Explicit, token);
            if (!result.Succeeded) return false;
            rules.MarkManualOverride(mouse.Binding);
            mouse.InvalidateEdit();
            return true;
        }
        finally { gate.Release(); }
    }

    private async Task<ProfileApplyResult> ApplyAsync(PackMouseEditor mouse, string name, PowerSourceKind power,
        MouseDpiReplayKind source, CancellationToken token, bool lighting = false)
    {
        var doc = document();
        var owner = profileName(mouse.Binding);
        var active = doc.ActiveProfileName;
        if (!doc.Profiles.TryGetValue(name, out var selected)) return ScopeChanged();
        bool Current() => ReferenceEquals(doc, document()) && ReferenceEquals(selected, doc.Profiles.GetValueOrDefault(name)) &&
            active == doc.ActiveProfileName && owner == profileName(mouse.Binding) && power == currentPower() &&
            (source != MouseDpiReplayKind.Startup || !mouse.HasUserEdit) && !mouse.Session.Closed && mice().Contains(mouse);
        if (!Current() || !PackMouseProfileApplier.SupportsReplay(mouse.Session)) return ScopeChanged();
        var coordinator = new DeviceProfileApplyCoordinator([new PackMouseProfileApplier(mouse.Session, Current, _previousPower)]);
        var summary = await coordinator.ApplyAsync(DeviceProfileSelection.For(doc, name), [mouse.Device], power, token,
            forceLighting: lighting, isAutomatic: source != MouseDpiReplayKind.Explicit, mouseDpiReplay: source);
        if (source == MouseDpiReplayKind.Startup && mouse.HasUserEdit) return new(0, []);
        if (!Current()) return ScopeChanged();
        var items = summary.Devices.Single().Items;
        return new(items.Count(item => item.Changed && item.Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified),
            items.Where(item => item.Status == ProfileSettingApplyStatus.Failed)
                .Select(item => $"{mouse.Device.Name}: {AppStrings.TryGet(item.Error ?? string.Empty) ?? AppStrings.Text("PackWriteFailed")}")
                .ToArray());
    }

    private static ProfileApplyResult ScopeChanged() => new(0, [AppStrings.Text("PackScopeChanged")]);
}
