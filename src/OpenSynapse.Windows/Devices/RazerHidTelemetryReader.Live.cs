using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class RazerHidTelemetryReader
{
    internal sealed record RazerHidLiveTelemetryReadResult(
        int? BatteryPercent,
        bool WirelessLinkDown,
        IReadOnlyList<string> Errors);

    public async ValueTask<RazerHidLiveTelemetryReadResult> ReadLiveAsync(
        ResolvedRazerDevice viper,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viper);
        // A stale 0xBF must not hide a different receiver or indefinitely mask a wake.
        var linkChecked = _sleepingMouse == viper.Descriptor && Environment.TickCount64 < _retryBatteryAt;
        if (linkChecked && await IsWirelessLinkDownAsync(viper, cancellationToken).ConfigureAwait(false))
        {
            return new RazerHidLiveTelemetryReadResult(null, true, []);
        }

        _sleepingMouse = null;
        int? batteryPercent = null;
        var errors = new List<string>();
        try
        {
            var response = await _client.QueryAsync(viper, CapabilityIds.BatteryGet, cancellationToken);
            batteryPercent = ViperProduct184Protocol.ParseBatteryPercent(
                response, RazerCapabilityClient.CreateRequest(viper, CapabilityIds.BatteryGet));
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add($"Mouse battery: {exception.Message}");
        }

        var wirelessLinkDown =
            !linkChecked && batteryPercent is null && errors.Count > 0 &&
            await IsWirelessLinkDownAsync(viper, cancellationToken).ConfigureAwait(false);
        if (wirelessLinkDown)
        {
            RememberSleepingMouse(viper);
            errors.Clear();
        }

        return new RazerHidLiveTelemetryReadResult(batteryPercent, wirelessLinkDown, errors);
    }

    private void RememberSleepingMouse(ResolvedRazerDevice mouse)
    {
        _sleepingMouse = mouse.Descriptor;
        _retryBatteryAt = Environment.TickCount64 + 10_000;
    }

    /// <summary>
    /// The dongle answers 0xBF itself, so it keeps reporting a device that sleeps or is
    /// switched off. A missing answer means the receiver itself is unhappy, not the mouse.
    /// </summary>
    private async ValueTask<bool> IsWirelessLinkDownAsync(
        ResolvedRazerDevice viper,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.QueryAsync(viper, CapabilityIds.WirelessLinkStatusGet, cancellationToken)
                .ConfigureAwait(false);
            var statuses = RazerPairingProtocol.ParseMultipleDeviceWirelessConnectionStatusV2(
                response, RazerCapabilityClient.CreateRequest(viper, CapabilityIds.WirelessLinkStatusGet));
            return statuses.Any(status =>
                status.ProductId == viper.Descriptor.ProductId &&
                status.Status != RazerPairingProtocol.WirelessLinkConnected);
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }
}
