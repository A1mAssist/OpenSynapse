using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerBleProfileApplier
{
    private static async Task ApplyDpiAsync(
        RazerBleDeviceService service,
        MouseProfileSettings settings,
        MouseDpiReplayKind replay,
        long? connection,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        var stages = settings.DpiStages;
        var target = ProfileResolver.GetDpiTarget(settings);
        if (stages is null && target is null) return;
        var key = stages is not null ? "ble.dpi-stages" : "ble.dpi";
        if (replay == MouseDpiReplayKind.Reconnect || connection is null || service.DpiConnection != connection)
        {
            results.Add(new(key, ProfileSettingApplyStatus.Skipped) { Changed = false });
            service.LogDpi($"source={replay} replay=skipped reason={(replay == MouseDpiReplayKind.Reconnect ? "reconnect" : "disconnected")}");
            return;
        }
        try
        {
            if (stages is { SynchronizeActiveDpi: true } && target is null)
                throw new InvalidDataException("The saved active DPI stage is invalid.");
            var profileId = await service.ResolveDpiProfileIdAsync(cancellationToken);
            if (settings.ActiveOnboardProfileId is { } expected && expected != profileId)
            {
                results.Add(new(key, ProfileSettingApplyStatus.Skipped) { Changed = false });
                service.LogDpi($"source={replay} slot={profileId} replay=skipped reason=onboard-selection");
                return;
            }
            var table = stages is not { Stages.Count: > 0 } ? null : new RazerBleDpiStages(stages.ActiveStage,
                stages.Stages.Select(stage => new RazerBleDpiStage(stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
            var result = await service.ApplyDpiSettingsAsync(profileId, table, target, replay.ToString(), null,
                cancellationToken, skipMatching: true, wake: replay == MouseDpiReplayKind.Wake,
                targetMatches: () => service.DpiConnection == connection && service.DpiProfileId == profileId);
            if (result.Skipped)
            {
                results.Add(new(key, ProfileSettingApplyStatus.Skipped) { Changed = false });
                return;
            }
            if (table is not null) results.Add(Applied("ble.dpi-stages") with { Changed = result.WroteTable });
            if (target.HasValue)
                results.Add(new("ble.dpi", result.LiveVerified ? ProfileSettingApplyStatus.Applied :
                    result.WroteLive ? ProfileSettingApplyStatus.AppliedUnverified : ProfileSettingApplyStatus.Skipped)
                    { Changed = result.WroteLive });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { results.Add(Failed(key, exception)); }
    }
}
