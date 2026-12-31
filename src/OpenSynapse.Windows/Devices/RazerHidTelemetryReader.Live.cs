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
}
