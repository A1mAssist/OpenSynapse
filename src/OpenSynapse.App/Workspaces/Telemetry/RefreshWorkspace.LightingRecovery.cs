using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace
{
    private async Task RestorePendingLightingAsync(CancellationToken cancellationToken)
    {
        if (!IsDisplayAvailable || StudioLightingActive?.Invoke() == true ||
            !_deviceOperationGate.Wait(0))
        {
            return;
        }

        try
        {
            var ruleTargets = ResolveRuleTargetInstanceIds();
            await _razerHid.RestoreInitialLightingAsync(
                _razerHid.CurrentConnections, cancellationToken, ruleTargets,
                powerSource: _currentPowerSource());
            var blade = _liteMode ? null : ActiveDescriptors.FirstOrDefault(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
            if (blade is not null && !ruleTargets.Contains(blade.Id))
            {
                // Cached fingerprints and endpoint keys skip successful writes, even without a page.
                await _lighting.ApplyLoadedProfileAsync(
                    blade, _lastPowerState ?? _currentPowerSource(), cancellationToken);
            }
        }
        finally
        {
            _deviceOperationGate.Release();
        }
    }
}
