using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class BladeTelemetryReader
{
    internal sealed record BladeLiveTelemetryReadResult(
        BladePerformanceMode? PerformanceMode,
        BladeFanMode? FanMode,
        int? FanTargetRpm,
        int? CurrentFanCpuRpm,
        int? CurrentFanGpuRpm,
        BladeGameModeTelemetry? GameMode,
        byte? Brightness,
        IReadOnlyList<string> Errors,
        bool LightingSuspended = false,
        byte? FanModeRaw = null);

    private string? _unsupportedBrightnessDevicePath;

    public async ValueTask<BladeLiveTelemetryReadResult> ReadLiveAsync(
        ResolvedRazerDevice blade,
        CancellationToken cancellationToken = default,
        bool readCpuFan = true,
        bool readGpuFan = true,
        bool readLighting = true)
    {
        readLighting &= !LightingHardwareControlDisabled;
        ArgumentNullException.ThrowIfNull(blade);
        var errors = new List<string>();
        var thermal = await ReadThermalStateAsync(
            blade, errors, updateValidation: false, cancellationToken);

        int? fanTargetRpm = null;
        if (blade.Owns(CapabilityIds.FanTargetGet))
        {
            try
            {
                fanTargetRpm = await _fan.ReadFanTargetRpmAsync(blade, cancellationToken, thermal.FanMode);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                if (thermal.FanMode == BladeFanMode.Manual || exception is NotSupportedException)
                {
                    errors.Add($"Fan target: {exception.Message}");
                }
            }
        }

        int? currentFanCpuRpm = null;
        int? currentFanGpuRpm = null;
        if (readCpuFan && blade.Owns(CapabilityIds.CurrentFanRpmGet))
        {
            try
            {
                currentFanCpuRpm = await _fan.ReadCurrentFanRpmAsync(
                    blade, BladeThermalProtocol.CpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Current CPU fan speed: {exception.Message}");
            }
        }

        if (readGpuFan && blade.Owns(CapabilityIds.CurrentFanRpmGet))
        {
            try
            {
                currentFanGpuRpm = await _fan.ReadCurrentFanRpmAsync(
                    blade, BladeThermalProtocol.GpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Current GPU fan speed: {exception.Message}");
            }
        }

        BladeGameModeTelemetry? gameMode = null;
        if (blade.Owns(CapabilityIds.GamingModeGet))
        {
            try
            {
                var response = await _client.QueryAsync(
                    blade, CapabilityIds.GamingModeGet, cancellationToken);
                gameMode = BladeSynapsePolicyProtocol.ParseGameMode(
                    response, BladeSynapsePolicyProtocol.CreateGetGameModeRequest());
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Gaming mode: {exception.Message}");
            }
        }

        byte? brightness = null;
        var lightingSuspended = !readLighting && blade.Owns(CapabilityIds.KeyboardBrightnessGet);
        if (readLighting && blade.Owns(CapabilityIds.KeyboardBrightnessGet) &&
            !StringComparer.OrdinalIgnoreCase.Equals(
                _unsupportedBrightnessDevicePath, blade.Descriptor.Id))
        {
            try
            {
                brightness = await _display.ReadBrightnessAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                if (IsUnsupportedBrightness(exception))
                {
                    _unsupportedBrightnessDevicePath = blade.Descriptor.Id;
                }
                else
                {
                    errors.Add($"Keyboard brightness: {exception.Message}");
                }
            }
        }

        return new BladeLiveTelemetryReadResult(
            thermal.PerformanceMode,
            thermal.FanMode,
            fanTargetRpm,
            currentFanCpuRpm,
            currentFanGpuRpm,
            gameMode,
            brightness,
            errors,
            lightingSuspended,
            thermal.Fan?.UnmappedValue);
    }

    private static bool IsUnsupportedBrightness(Exception exception) =>
        exception is NotSupportedException ||
        exception.Message.Contains("does not support this command", StringComparison.OrdinalIgnoreCase);

    private async ValueTask<ThermalState> ReadThermalStateAsync(
        ResolvedRazerDevice blade,
        List<string> errors,
        bool updateValidation,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<byte[]>? thermalReports = null;
        try
        {
            thermalReports = await _fan.ReadThermalReportsAsync(blade, cancellationToken);
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add($"Performance and fan state: {exception.Message}");
        }

        if (thermalReports is null)
        {
            return new ThermalState(null, null, false);
        }

        var cpu = thermalReports[0];
        var gpu = thermalReports[1];
        const int performance = RazerFeatureReport.ArgumentsOffset + 2;
        const int fan = RazerFeatureReport.ArgumentsOffset + 3;

        BladePerformanceMode? performanceMode = null;
        if (cpu[performance] == gpu[performance])
        {
            try
            {
                performanceMode = ParseBladePerformanceMode(cpu[performance]);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Performance mode: {exception.Message}");
            }
        }
        else
        {
            errors.Add(BladeCapabilityErrors.FanZonesPerformanceMismatch);
        }

        BladeFanReading? fanReading = null;
        if (cpu[fan] == gpu[fan])
        {
            try
            {
                fanReading = BladeFanReading.Parse(cpu[fan]);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Fan mode: {exception.Message}");
            }
        }
        else
        {
            errors.Add(BladeCapabilityErrors.FanZonesFanMismatch);
        }

        if (updateValidation && performanceMode is not null)
        {
            _validation.PerformancePath = blade.Descriptor.Id;
        }

        return new ThermalState(performanceMode, fanReading, performanceMode is not null);
    }

    private readonly record struct ThermalState(
        BladePerformanceMode? PerformanceMode,
        BladeFanReading? Fan,
        bool Succeeded)
    {
        internal BladeFanMode? FanMode => Fan?.Mode;
    }
}
