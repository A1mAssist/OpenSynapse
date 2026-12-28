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
        byte? FanModeRaw = null,
        BladeLiveSettings? Settings = null);

    private string? _unsupportedBrightnessDevicePath;

    public async ValueTask<BladeLiveTelemetryReadResult> ReadLiveAsync(
        ResolvedRazerDevice blade,
        CancellationToken cancellationToken = default,
        bool readCpuFan = true,
        bool readGpuFan = true,
        bool readLighting = true,
        bool readSettings = false)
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
        var lightingSuspended = !readLighting &&
            (blade.Owns(CapabilityIds.KeyboardBrightnessGet) || blade.Owns(CapabilityIds.KeyboardEffectGet));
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

        var settings = readSettings
            ? await ReadSettingsAsync(blade, errors, thermal.Succeeded, readLighting, live: true, cancellationToken)
            : null;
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
            thermal.Fan?.UnmappedValue, settings);
    }

    private async Task<BladeLiveSettings> ReadSettingsAsync(
        ResolvedRazerDevice blade, List<string> errors, bool thermalReady, bool readLighting,
        bool live, CancellationToken cancellationToken)
    {
        // Only discovery validates a report. Never probe rejected commands on a live tick.
        bool CanRead(string capability, string? validatedPath) => blade.Owns(capability) &&
            (!live || StringComparer.OrdinalIgnoreCase.Equals(validatedPath, blade.Descriptor.Id));

        BladeLighting2023Effect? bladeKeyboardEffect = null;
        int? bladeChargeLimitPercent = null;
        BladeCpuBoostMode? bladeCpuBoostMode = null;
        BladeGpuBoostMode? bladeGpuBoostMode = null;
        BladeMaxFanMode? bladeMaxFanMode = null;
        bool? bladeCpuPowerBoostEnabled = null;
        bool? bladeOneTimeFullChargeEnabled = null;
        bool? bladeLocalDimmingEnabled = null;
        BladeAdapterPowerSnapshot? bladeAdapterPower = null;

        if (thermalReady && CanRead(CapabilityIds.BoostGet, _validation.BoostPath))
        {
            try
            {
                var boostState = await _power.ReadBoostStateAsync(blade, cancellationToken);
                bladeCpuBoostMode = boostState.Cpu;
                bladeGpuBoostMode = boostState.Gpu;
                if (!live) _validation.BoostPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"CPU/GPU Boost: {exception.Message}");
            }
        }

        if (CanRead(CapabilityIds.ChargeLimitGet, _validation.ChargeLimitPath))
        {
            try
            {
                bladeChargeLimitPercent = await BladePowerTelemetryShared.ReadChargeLimitAsync(
                    _client, blade, cancellationToken);
                if (!live) _validation.ChargeLimitPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Charge limit: {exception.Message}");
            }
        }

        if (CanRead(CapabilityIds.PowerModeGet, _validation.PowerModePath))
        {
            try
            {
                var powerModeMask = await _power.ReadPowerModeMaskAsync(blade, cancellationToken);
                // Synapse shares this bitmask across models, so a readable Max Fan bit
                // is not evidence of support. Only an audited model may expose it.
                if (blade.SupportsMaxFan)
                {
                    bladeMaxFanMode = BladePowerTelemetryShared.ToMaxFanMode(powerModeMask);
                }
                if (blade.SupportsCpuPowerBoost)
                {
                    bladeCpuPowerBoostEnabled =
                        (powerModeMask & BladePowerModeProtocol.CpuPowerBoostBit) != 0;
                }
                bladeOneTimeFullChargeEnabled =
                    (powerModeMask & BladePowerModeProtocol.OneTimeFullChargeBit) != 0;
                if (!live || _validation.LocalDimmingPath == blade.Descriptor.Id &&
                    BladeModelCapabilities.SupportsLocalDimming(blade.Descriptor.ProductId))
                    bladeLocalDimmingEnabled = (powerModeMask & BladePowerModeProtocol.LocalDimmingBit) != 0;
                if (!live) _validation.PowerModePath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Power Mode Control: {exception.Message}");
            }
        }

        if (readLighting && CanRead(CapabilityIds.KeyboardEffectGet, _validation.KeyboardEffectPath))
        {
            try
            {
                bladeKeyboardEffect = (await _client.QueryAsync(
                    blade, CapabilityIds.KeyboardEffectGet, cancellationToken)) is { } effectResponse
                    ? BladeLighting2023Protocol.ParseEffect(effectResponse)
                    : null;
                if (!live) _validation.KeyboardEffectPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Keyboard effect: {exception.Message}");
            }
        }

        if (CanRead(CapabilityIds.AdapterPowerGet, _validation.AdapterPowerPath))
        {
            try
            {
                bladeAdapterPower = await BladePowerTelemetryShared.ReadAdapterPowerAsync(_client, blade, cancellationToken);
                if (!live) _validation.AdapterPowerPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Adapter power: {exception.Message}");
            }
        }

        return new BladeLiveSettings(bladeChargeLimitPercent, bladeOneTimeFullChargeEnabled,
            bladeCpuBoostMode, bladeGpuBoostMode, bladeMaxFanMode, bladeCpuPowerBoostEnabled,
            bladeLocalDimmingEnabled, bladeKeyboardEffect, bladeAdapterPower);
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
