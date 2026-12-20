using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App.ViewModels;

internal static class AccessoryProfileReplay
{
    [NotProfileScoped]
    public static async Task ApplyAsync(
        MainViewModel viewModel,
        LocalDiagnosticLog diagnosticLog,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        var tasks = new List<Task>();
        Add(viewModel.CoolingPad.IsConnected, () =>
            viewModel.CoolingPad.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        Add(viewModel.Kiyo.IsConnected, () =>
            viewModel.Kiyo.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        var ruleTargets = viewModel.Refresh.ResolveRuleTargetInstanceIds();
        foreach (var connection in viewModel.Accessories.HeadsetAudioConnections)
        {
            Add(connection.HasControlInterface && !ruleTargets.Contains(connection.DevicePath), () =>
                viewModel.Accessories.ApplyHeadsetProfileAsync(connection, powerSource, cancellationToken));
        }
        Add(viewModel.SelectedAwBleHeadset is not null, () =>
            viewModel.SelectedAwBleHeadset!.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        if (viewModel.ConnectedBlackShark is { } blackShark)
            Add(true, () => blackShark.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        Add(viewModel.Accessories.SelectedGamepad is not null, () =>
            viewModel.Accessories.SelectedGamepad!.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        foreach (var keyboard in viewModel.Accessories.KeyboardDevices.ToArray())
        {
            Add(!ruleTargets.Contains(keyboard.Detail.RuleInstanceId), () =>
                keyboard.Detail.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        }
        Add(viewModel.Accessories.SelectedChroma is not null, () =>
            viewModel.Accessories.SelectedChroma!.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        Add(viewModel.Accessories.HasMonitorStandControllers, () =>
            viewModel.Accessories.ApplyMonitorStandProfilesAsync(powerSource, cancellationToken));
        Add(viewModel.Accessories.HasPwmControllers, () =>
            viewModel.Accessories.ApplyPwmProfilesAsync(powerSource, cancellationToken));
        Add(viewModel.Accessories.RazerIot.HasManagedDevices, () =>
            viewModel.Accessories.RazerIot.ApplyPersistedProfileAsync(cancellationToken));
        Add(viewModel.RazerHid.KrakenDevices.Count > 0, () =>
            viewModel.RazerHid.ApplyKrakenProfilesAsync(powerSource, cancellationToken));
        Add(viewModel.RazerHid.SelectedDevice?.Soundbar is not null, () =>
            viewModel.RazerHid.SelectedDevice!.Soundbar!.ApplyPersistedProfileAsync(powerSource, cancellationToken));
        Add(true, () => viewModel.RazerHid.ApplyNommoProfilesAsync(powerSource, cancellationToken));

        await Task.WhenAll(tasks);

        void Add(bool condition, Func<Task> apply)
        {
            if (condition)
            {
                tasks.Add(ApplySafelyAsync(apply));
            }
        }

        async Task ApplySafelyAsync(Func<Task> apply)
        {
            try
            {
                await apply();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                diagnosticLog.TryWrite("profile", $"accessory replay failed: {exception.Message}");
            }
        }
    }
}
