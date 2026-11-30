namespace OpenSynapse.Core.Devices;

public static class RazerDeviceTelemetryMerge
{
    /// <summary>
    /// A sleeping Viper stops answering every read. Keep the last confirmed values so
    /// diagnostics do not turn a live mouse into six "not read" rows between wake-ups.
    /// </summary>
    public static RazerDeviceTelemetry KeepLastViperValues(
        RazerDeviceTelemetry telemetry,
        RazerDeviceTelemetry? previous) =>
        telemetry.ViperWirelessLinkDown && previous is not null
            ? telemetry with
            {
                ViperBatteryPercent = telemetry.ViperBatteryPercent ?? previous.ViperBatteryPercent,
                ViperPollingRateHertz = telemetry.ViperPollingRateHertz ?? previous.ViperPollingRateHertz,
                ViperDpiX = telemetry.ViperDpiX ?? previous.ViperDpiX,
                ViperDpiY = telemetry.ViperDpiY ?? previous.ViperDpiY,
                ViperIdleSeconds = telemetry.ViperIdleSeconds ?? previous.ViperIdleSeconds,
                ViperDpiStages = telemetry.ViperDpiStages ?? previous.ViperDpiStages,
                ViperLowBatteryThresholdRaw =
                    telemetry.ViperLowBatteryThresholdRaw ?? previous.ViperLowBatteryThresholdRaw,
            }
            : telemetry;
}
