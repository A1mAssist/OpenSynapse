using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal static class HidProfileReplay
{
    internal static bool IsTarget(RazerHidDeviceConnection connection) =>
        connection.Definition.Category is DeviceCategory.Mouse or DeviceCategory.Keyboard ||
        connection.Definition.Category == DeviceCategory.Accessory &&
        connection.Definition.ProductId == LeviathanV2XProtocol.ProductId;

    // USB enumeration omits receiver children and the instance keys used when saving settings.
    internal static DeviceDescriptor[] SelectTargets(ProfileDocument profile,
        IReadOnlyList<RazerHidDeviceConnection> connections, IReadOnlySet<string>? ruleTargets)
    {
        profile.Profiles.TryGetValue(profile.ActiveProfileName, out var active);
        return connections.Where(IsTarget)
            .Where(connection => !connection.IsDisconnected && ruleTargets?.Contains(connection.InstanceId) != true)
            .Select(connection => connection.ToDescriptor())
            .Where(device => active is null || !ProfileDeviceBindings.IsExcluded(active, ProfileResolver.GetDeviceKey(device)))
            .ToArray();
    }

    internal static ProfileApplyResult Merge(ProfileApplyResult previous, DeviceProfileApplySummary replay,
        bool reportSkipped, Action<string> invalidateMappings)
    {
        var applied = previous.AppliedCount;
        var errors = previous.Errors.Concat(replay.Errors).ToList();
        foreach (var result in replay.Devices)
        {
            if (result.InstanceId is { Length: > 0 } instance && RazerHidProfileApplier.ShouldRefreshMappings(result))
                invalidateMappings(instance);
            foreach (var item in result.Items)
            {
                if (item.Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified)
                    applied++;
                if (reportSkipped && result.Status == ProfileDeviceApplyStatus.Skipped && item.Error is not null)
                    errors.Add(item.Error);
            }
        }
        return previous with { AppliedCount = applied, Errors = errors };
    }
}
