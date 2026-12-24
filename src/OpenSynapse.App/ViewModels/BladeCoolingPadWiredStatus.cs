using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    private bool _coolingPadWiredStatusLogged;

    /// <summary>
    /// Replays Synapse's hyperBoostSystem fan sync for the EC: the connected cooling pad
    /// list unlocks HyperBoost's additional CPU/GPU power budget. The EC forgets the list
    /// on a reboot or sleep, so every successful presence refresh re-sends it. A failure
    /// only costs the extra budget; it must not take the pad controls or mode switch down.
    /// </summary>
    private async Task NotifyCoolingPadConnectedAsync(CancellationToken cancellationToken)
    {
        if (!BladeModelCapabilities.SupportsHyperBoost(_blade._bladeProductId))
        {
            return;
        }

        try
        {
            var sent = await _deviceTelemetryReader.SetBladeCoolingPadConnectionAsync(
                ActiveDescriptors, connected: true, cancellationToken);
            if (!sent)
            {
                _diagnosticLog.TryWrite(
                    "blade-performance",
                    $"Cooling pad wired status was not sent: capability unavailable for 0x{_blade._bladeProductId:X4}.");
            }
            else if (!_coolingPadWiredStatusLogged)
            {
                _coolingPadWiredStatusLogged = true;
                _diagnosticLog.TryWrite(
                    "blade-performance",
                    $"Cooling pad wired status sent for 0x{_blade._bladeProductId:X4}.");
            }
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _diagnosticLog.TryWrite(
                "blade-performance",
                $"Cooling pad wired status failed: {exception.Message}");
        }
    }
}
