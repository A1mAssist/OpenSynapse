using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerBleProfileApplier
{
    private static async Task ApplyDpiAsync(
        RazerBleDeviceService service,
        MouseProfileSettings settings,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        if (settings.DpiStages is not { Stages.Count: > 0 } &&
            (settings.DpiX is null || settings.DpiY is null)) return;
        byte profileId;
        try
        {
            profileId = await service.ResolveDpiProfileIdAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            results.Add(Failed(settings.DpiStages is { Stages.Count: > 0 } ? "ble.dpi-stages" : "ble.dpi", exception));
            return;
        }
        if (settings.DpiStages is { Stages.Count: > 0 } stages)
        {
            var desired = new RazerBleDpiStages(
                stages.ActiveStage,
                stages.Stages
                    .Select(stage => new RazerBleDpiStage(stage.Number, stage.X, stage.Y, stage.Z))
                    .ToArray());
            await ApplySettingAsync(
                results, "ble.dpi-stages",
                token => service.ReadDpiStagesAsync(profileId, token),
                (value, token) => service.SetDpiStagesAsync(value, profileId, token),
                desired, DpiStagesEqual, cancellationToken);
            if (!stages.SynchronizeActiveDpi) return;
        }

        if (settings.DpiX is { } x && settings.DpiY is { } y)
        {
            (int X, int Y) desired = (x, y);
            await ApplySettingAsync(
                results, "ble.dpi",
                async token =>
                {
                    var dpi = await service.ReadDpiAsync(profileId, token);
                    return (dpi.X, dpi.Y);
                },
                async (value, token) => _ = await service.SetDpiAsync(value.X, value.Y, profileId, token),
                desired, (left, right) => left == right, cancellationToken);
        }
    }

    private static bool DpiStagesEqual(RazerBleDpiStages left, RazerBleDpiStages right) =>
        left.ActiveStage == right.ActiveStage &&
        left.Stages.Count == right.Stages.Count &&
        left.Stages.Zip(right.Stages).All(pair => pair.First == pair.Second);
}
