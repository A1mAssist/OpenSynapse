using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class BladeTelemetryReader
{
    private static bool LightingHardwareControlDisabled =>
        OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;

    private readonly RazerDeviceResolver _resolver;
    private readonly RazerCapabilityClient _client;
    private readonly BladeValidationState _validation = new();
    private readonly BladeFanTelemetryReader _fan;
    private readonly BladePowerTelemetryReader _power;
    private readonly BladeDisplayTelemetryReader _display;

    public BladeTelemetryReader(RazerDeviceResolver resolver, RazerCapabilityClient client,
        Func<bool>? performanceCompatibilityEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _fan = new BladeFanTelemetryReader(resolver, client);
        _power = new BladePowerTelemetryReader(resolver, client, _validation, _fan, performanceCompatibilityEnabled);
        _fan.CaptureBoostState = _power.ReadBoostStateAsync;
        _fan.RestoreBoostState = _power.TryRestoreBoostLevelsAsync;
        _display = new BladeDisplayTelemetryReader(resolver, client, _validation);
    }

    public async ValueTask<BladeTelemetryReadResult> ReadAsync(
        ResolvedRazerDevice blade,
        CancellationToken cancellationToken = default,
        bool readLighting = true)
    {
        readLighting &= !LightingHardwareControlDisabled;
        ResetValidation();
        byte? bladeBrightness = null;
        bool? bladeVcLed = null;
        BladePerformanceMode? bladePerformanceMode = null;
        BladeLighting2023Effect? bladeKeyboardEffect = null;
        BladeFanMode? bladeFanMode = null;
        int? bladeFanTargetRpm = null;
        int? bladeChargeLimitPercent = null;
        BladeCpuBoostMode? bladeCpuBoostMode = null;
        BladeGpuBoostMode? bladeGpuBoostMode = null;
        BladeMaxFanMode? bladeMaxFanMode = null;
        bool? bladeCpuPowerBoostEnabled = null;
        int? bladeCurrentFanCpuRpm = null;
        int? bladeCurrentFanGpuRpm = null;
        byte? bladeAdvancedFanCpuModeRaw = null;
        byte? bladeAdvancedFanGpuModeRaw = null;
        BladeLogoMode? bladeLogoMode = null;
        byte? bladeLogoEffectRaw = null;
        BladeGameModeTelemetry? bladeGameMode = null;
        bool? bladeStartupAnimationEnabled = null;
        BladeNativeDisplayMode? bladeNativeDisplayMode = null;
        BladeSkuHardwareConfiguration? bladeSkuHardwareConfiguration = null;
        bool? bladeOneTimeFullChargeEnabled = null;
        bool? bladeLocalDimmingEnabled = null;
        bool? bladeFnKeyMultimediaPrimary = null;
        BladeFanTargetRange? bladeFanRange = null;
        string? bladeMcuVersion = null;
        BladeAdapterPowerSnapshot? bladeAdapterPower = null;
        bool? bladeAutoSleepEnabled = null;
        BladeTimeToDimTelemetry? bladeTimeToDim = null;
        bool? bladeIndicatorLedEnabled = null;
        BladeGpuCardDetectionTelemetry? bladeGpuCardDetection = null;
        var errors = new List<string>();
        // Capabilities absent from this model's manifest are not attempted, so a
        // Blade family that never owned a report never logs a phantom error.
        var owns = blade.Owns;
        var lightingSuspended = !readLighting &&
            (owns(CapabilityIds.KeyboardBrightnessGet) || owns(CapabilityIds.KeyboardEffectGet));
        var canWriteAutoSleep = owns(CapabilityIds.AutoSleepSet) && blade.AllowsControlWrites;
        var canWriteTimeToDim = owns(CapabilityIds.TimeToDimSet) && blade.AllowsControlWrites;
        var canWriteIndicatorLed = owns(CapabilityIds.IndicatorLedSet) && blade.AllowsControlWrites;
        var canWriteGpuCardDetection = owns(CapabilityIds.GpuCardDetectionSet) && blade.AllowsControlWrites;
        var bladeThermalReadSucceeded = false;
        if (readLighting && owns(CapabilityIds.KeyboardBrightnessGet))
        {
            try
            {
                // The two Blade families report brightness in different argument
                // positions, so each uses its own parser instead of a shared offset.
                bladeBrightness = await _display.ReadBrightnessAsync(blade, cancellationToken);
                _validation.BrightnessPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                if (IsUnsupportedBrightness(exception))
                {
                    _unsupportedBrightnessDevicePath = blade.Descriptor.Id;
                }
                errors.Add($"Keyboard brightness: {exception.Message}");
            }
        }

        if (readLighting && owns(CapabilityIds.KeyboardEffectGet))
        {
            try
            {
                bladeKeyboardEffect = (await _client.QueryAsync(
                    blade, CapabilityIds.KeyboardEffectGet, cancellationToken)) is { } effectResponse
                    ? BladeLighting2023Protocol.ParseEffect(effectResponse)
                    : null;
                _validation.KeyboardEffectPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Keyboard effect: {exception.Message}");
            }
        }

        if (readLighting && BladeModelCapabilities.SupportsVcLed(blade.Descriptor.ProductId) &&
            owns(CapabilityIds.KeyboardBrightnessGet))
        {
            try
            {
                bladeVcLed = await _display.ReadVcLedAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Vapour-chamber LED: {exception.Message}");
            }
        }

        // The performance mode and the fan mode travel in one report, but they are
        // independent facts. A model whose firmware reports a performance mode the
        // contract does not know must not lose its fan controls, so each is read on
        // its own and a failure of one does not hide the other.
        var thermal = await ReadThermalStateAsync(
            blade, errors, updateValidation: true, cancellationToken);
        bladePerformanceMode = thermal.PerformanceMode;
        bladeFanMode = thermal.FanMode;
        bladeThermalReadSucceeded = thermal.Succeeded;

        if (bladeThermalReadSucceeded &&
            thermal.PerformanceMode is BladePerformanceMode thermalMode &&
            owns(CapabilityIds.FanInformationGet))
        {
            bladeFanRange = await _fan.ReadFanRangeAsync(
                blade, thermalMode, cancellationToken);
        }

        if (owns(CapabilityIds.FanTargetGet))
        {
            try
            {
                // Always attempt the target read: some models keep a manual fan target
                // without ever reporting the fan mode as manual. A failure in automatic
                // mode is expected, so it stays out of the diagnostics, but a successful
                // answer still proves the report works.
                bladeFanTargetRpm = await _fan.ReadFanTargetRpmAsync(blade, cancellationToken, bladeFanMode);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                if (bladeFanMode == BladeFanMode.Manual || exception is NotSupportedException)
                {
                    errors.Add($"Fan target: {exception.Message}");
                }
            }
        }

        if (owns(CapabilityIds.CurrentFanRpmGet))
        {
            try
            {
                bladeCurrentFanCpuRpm = await _fan.ReadCurrentFanRpmAsync(
                    blade, BladeThermalProtocol.CpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Current CPU fan speed: {exception.Message}");
            }

            try
            {
                bladeCurrentFanGpuRpm = await _fan.ReadCurrentFanRpmAsync(
                    blade, BladeThermalProtocol.GpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Current GPU fan speed: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.AdvancedFanModeGet))
        {
            try
            {
                bladeAdvancedFanCpuModeRaw = await _fan.ReadAdvancedFanModeAsync(
                    blade, BladeThermalProtocol.CpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"CPU advanced fan mode: {exception.Message}");
            }

            try
            {
                bladeAdvancedFanGpuModeRaw = await _fan.ReadAdvancedFanModeAsync(
                    blade, BladeThermalProtocol.GpuFanId, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"GPU advanced fan mode: {exception.Message}");
            }
        }

        if (bladeThermalReadSucceeded && owns(CapabilityIds.BoostGet))
        {
            try
            {
                var boostState = await _power.ReadBoostStateAsync(blade, cancellationToken);
                bladeCpuBoostMode = boostState.Cpu;
                bladeGpuBoostMode = boostState.Gpu;
                _validation.BoostPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"CPU/GPU Boost: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.ChargeLimitGet))
        {
            try
            {
                bladeChargeLimitPercent = await BladePowerTelemetryShared.ReadChargeLimitAsync(
                    _client, blade, cancellationToken);
                _validation.ChargeLimitPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Charge limit: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.PowerModeGet))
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
                bladeLocalDimmingEnabled =
                    (powerModeMask & BladePowerModeProtocol.LocalDimmingBit) != 0;
                _validation.PowerModePath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Power Mode Control: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.GamingModeGet))
        {
            try
            {
                var response = await _client.QueryAsync(
                    blade, CapabilityIds.GamingModeGet, cancellationToken);
                bladeGameMode = BladeSynapsePolicyProtocol.ParseGameMode(
                    response, BladeSynapsePolicyProtocol.CreateGetGameModeRequest());
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Gaming mode: {exception.Message}");
            }
        }

        if (!LightingHardwareControlDisabled && owns(CapabilityIds.StartupAnimationGet))
        {
            try
            {
                bladeStartupAnimationEnabled =
                    (await _display.ReadStartupAnimationAsync(blade, cancellationToken)).Enabled;
                _validation.StartupAnimationPath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Startup animation: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.FnKeySwapGet))
        {
            try
            {
                var response = await _client.QueryAsync(blade, CapabilityIds.FnKeySwapGet, cancellationToken);
                bladeFnKeyMultimediaPrimary = BladeSynapsePolicyProtocol.ParseFnKeySwap(
                    response, RazerCapabilityClient.CreateRequest(blade, CapabilityIds.FnKeySwapGet)).MultiFunctionPrimary;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Fn row behavior (swap): {exception.Message}");
            }
        }
        else if (owns(CapabilityIds.FnKeyGet))
        {
            try
            {
                var response = await _client.QueryAsync(blade, CapabilityIds.FnKeyGet, cancellationToken);
                bladeFnKeyMultimediaPrimary = BladeSynapsePolicyProtocol.ParseFnKeyState(
                    response, RazerCapabilityClient.CreateRequest(blade, CapabilityIds.FnKeyGet)).MultiFunctionPrimary;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Fn row behavior: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.McuVersionGet))
        {
            try
            {
                var response = await _client.QueryAsync(blade, CapabilityIds.McuVersionGet, cancellationToken);
                bladeMcuVersion = BladeMcuVersionProtocol.Parse(
                    response, RazerCapabilityClient.CreateRequest(blade, CapabilityIds.McuVersionGet));
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"MCU firmware version: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.AdapterPowerGet))
        {
            try
            {
                var response = await _client.QueryAsync(blade, CapabilityIds.AdapterPowerGet, cancellationToken);
                bladeAdapterPower = BladeAdapterPowerProtocol.Parse(
                    response, RazerCapabilityClient.CreateRequest(blade, CapabilityIds.AdapterPowerGet));
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Adapter power: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.AutoSleepGet))
        {
            try
            {
                bladeAutoSleepEnabled = await ReadAutoSleepAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Auto sleep: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.TimeToDimGet))
        {
            try
            {
                bladeTimeToDim = await ReadTimeToDimAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Time to dim: {exception.Message}");
            }
        }

        if (!LightingHardwareControlDisabled && owns(CapabilityIds.IndicatorLedGet))
        {
            try
            {
                bladeIndicatorLedEnabled = await ReadIndicatorLedAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Indicator LED: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.GpuCardDetectionGet))
        {
            try
            {
                bladeGpuCardDetection = await ReadGpuCardDetectionAsync(blade, cancellationToken);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"GPU card detection: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.NativeDisplayModeGet))
        {
            try
            {
                bladeNativeDisplayMode = await _display.ReadNativeDisplayModeAsync(blade, cancellationToken);
                _validation.NativeDisplayModePath = blade.Descriptor.Id;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Native display mode: {exception.Message}");
            }
        }

        if (owns(CapabilityIds.SkuHardwareConfigurationGet))
        {
            try
            {
                var response = await _client.QueryAsync(
                    blade, CapabilityIds.SkuHardwareConfigurationGet, cancellationToken);
                bladeSkuHardwareConfiguration = BladeProduct710Protocol.ParseSkuHardwareConfiguration(
                    response, RazerCapabilityClient.CreateRequest(blade, CapabilityIds.SkuHardwareConfigurationGet));
                if (bladeSkuHardwareConfiguration.Value.MiniLedResolution &&
                    BladeModelCapabilities.SupportsLocalDimming(blade.Descriptor.ProductId))
                {
                    _validation.LocalDimmingPath = _validation.PowerModePath;
                }
                else
                {
                    bladeLocalDimmingEnabled = null;
                }
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"SKU hardware configuration: {exception.Message}");
            }
        }

        // 07:8F is shared and can answer even on a non-MiniLED panel; only a
        // successful SKU report on a model that publishes hasLocalDimming may
        // promote local dimming to a supported control.
        if (bladeSkuHardwareConfiguration?.MiniLedResolution != true ||
            !BladeModelCapabilities.SupportsLocalDimming(blade.Descriptor.ProductId))
        {
            bladeLocalDimmingEnabled = null;
        }

        try
        {
            if (!LightingHardwareControlDisabled && owns(CapabilityIds.LogoPowerGet))
            {
                var logo = await _display.ReadLogoStateAsync(blade, cancellationToken);
                bladeLogoMode = logo.CombinedMode;
                bladeLogoEffectRaw = logo is { Powered: true, PoweredMode: null } ? logo.RawMode : null;
                _validation.LogoPath = blade.Descriptor.Id;
            }
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add($"Blade Logo: {exception.Message}");
        }

        var contended = _client.IsContended(blade.Descriptor.Id);
        // When the user hands lighting HID to another app, a contended Blade
        // feature channel is expected. Do not turn that choice into a page full
        // of per-setting failures. A disagreement already read from both zones
        // is independent of a later channel failure.
        var effectiveErrors = LightingHardwareControlDisabled && contended
            ? errors.Where(BladeCapabilityErrors.IsZoneMismatch).ToArray()
            : (IReadOnlyList<string>)errors;
        return new BladeTelemetryReadResult(
            bladeBrightness,
            bladePerformanceMode,
            bladeKeyboardEffect,
            bladeFanMode,
            bladeFanTargetRpm,
            bladeChargeLimitPercent,
            bladeCpuBoostMode,
            bladeGpuBoostMode,
            bladeMaxFanMode,
            bladeCpuPowerBoostEnabled,
            bladeCurrentFanCpuRpm,
            bladeCurrentFanGpuRpm,
            bladeAdvancedFanCpuModeRaw,
            bladeAdvancedFanGpuModeRaw,
            bladeLogoMode,
            bladeLogoEffectRaw,
            bladeGameMode, blade.Owns(CapabilityIds.GamingModeSet),
            bladeStartupAnimationEnabled,
            bladeNativeDisplayMode,
            bladeSkuHardwareConfiguration,
            bladeOneTimeFullChargeEnabled,
            bladeLocalDimmingEnabled,
            bladeFnKeyMultimediaPrimary,
            bladeMcuVersion,
            bladeAdapterPower,
            bladeAutoSleepEnabled,
            bladeTimeToDim,
            bladeIndicatorLedEnabled,
            bladeGpuCardDetection,
            canWriteAutoSleep,
            canWriteTimeToDim,
            canWriteIndicatorLed,
            canWriteGpuCardDetection,
            effectiveErrors,
            bladeFanRange,
            contended,
            lightingSuspended,
            LightingHardwareControlDisabled,
            BladeVcLed: bladeVcLed,
            BladeFanModeRaw: thermal.Fan?.UnmappedValue);
    }

    public void ResetValidation() => _validation.Reset();

    public ValueTask<byte> SetBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte brightness,
        CancellationToken cancellationToken = default,
        bool verifyReadback = true)
    {
        if (LightingHardwareControlDisabled)
        {
            return ValueTask.FromResult(brightness);
        }

        return _display.SetBladeKeyboardBrightnessAsync(
            devices, brightness, cancellationToken, verifyReadback);
    }

    public ValueTask<bool> ReadBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _display.ReadBladeVcLedAsync(devices, cancellationToken);

    public ValueTask<bool> SetBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _display.SetBladeVcLedAsync(devices, enabled, cancellationToken);

    public ValueTask<byte> ReadBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return ValueTask.FromResult<byte>(0);
        }

        return _display.ReadBladeKeyboardBrightnessAsync(devices, cancellationToken);
    }

    public ValueTask<BladeLighting2023Effect> SetBlade2023KeyboardEffectAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLighting2023Effect effect,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return ValueTask.FromResult(effect);
        }

        return _display.SetBlade2023KeyboardEffectAsync(devices, effect, cancellationToken);
    }

    public ValueTask<BladePerformanceMode> SetBladePerformanceModeAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken = default, bool coolingPadConnected = false) =>
        _power.SetBladePerformanceModeAsync(devices, mode, cancellationToken, coolingPadConnected);

    internal ValueTask<BladePerformanceTransition> SetPerformanceModeWithTransitionAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken, bool coolingPadConnected) =>
        _power.SetPerformanceModeWithTransitionAsync(devices, mode, cancellationToken, coolingPadConnected);

    public ValueTask<BladePerformanceMode> SetBladePerformanceModeFastAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken = default, bool coolingPadConnected = false) =>
        _power.SetBladePerformanceModeFastAsync(devices, mode, cancellationToken, coolingPadConnected);

    public ValueTask<BladeGameModeTelemetry> SetBladeGameModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeGameModeAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeFnKeyStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool multiFunctionPrimary,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeFnKeyStateAsync(devices, multiFunctionPrimary, cancellationToken);

    public ValueTask<BladeFanControlState> SetBladeFanAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? cpuTargetRpm,
        int? gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _fan.SetBladeFanAsync(devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> ReadBladeFanControlStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _fan.ReadBladeFanControlStateAsync(devices, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> SetBladeFanTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _fan.SetBladeFanTargetsAsync(devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> SetBladeFanCurveTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _fan.SetBladeFanCurveTargetsAsync(devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeCpuBoostMode> SetBladeCpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeCpuBoostMode mode,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeCpuBoostModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeGpuBoostMode> SetBladeGpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeGpuBoostMode mode,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeGpuBoostModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeMaxFanMode> SetBladeMaxFanModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeMaxFanMode mode,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeMaxFanModeAsync(devices, mode, cancellationToken);

    public ValueTask<bool> SetBladeOneTimeFullChargeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeOneTimeFullChargeAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeLocalDimmingAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeLocalDimmingAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeCpuPowerBoostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeCpuPowerBoostAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeStartupAnimationAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return ValueTask.FromResult(enabled);
        }

        return _display.SetBladeStartupAnimationAsync(devices, enabled, cancellationToken);
    }

    public ValueTask<BladeNativeDisplayMode> SetBladeNativeDisplayModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeNativeDisplayMode mode,
        CancellationToken cancellationToken = default) =>
        _display.SetBladeNativeDisplayModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeDisplayMuxStatus> ReadBladeDisplayMuxStatusAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _display.ReadBladeDisplayMuxStatusAsync(devices, cancellationToken);

    public ValueTask<BladeDisplayMuxSwitchResult> SetBladeDisplayMuxModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeDisplayMuxMode mode,
        CancellationToken cancellationToken = default) =>
        _display.SetBladeDisplayMuxModeAsync(devices, mode, cancellationToken);

    public ValueTask<int> SetBladeChargeLimitAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default) =>
        _power.SetBladeChargeLimitAsync(devices, percent, cancellationToken);

    public ValueTask<BladeLogoMode> SetBladeLogoModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLogoMode mode,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return ValueTask.FromResult(mode);
        }

        return _display.SetBladeLogoModeAsync(devices, mode, cancellationToken);
    }

    internal static BladePerformanceMode ParseBladePerformanceMode(byte value) =>
        BladeFanTelemetryReader.ParsePerformanceMode(value);

    internal static int DecodeBladeChargeLimit(byte value) =>
        BladePowerTelemetryShared.DecodeChargeLimit(value);

    internal static void EnsureControlWritesAdmitted(ResolvedRazerDevice blade)
    {
        if (!blade.AllowsControlWrites)
        {
            throw new InvalidOperationException(
                "Control writes are not admitted for this Blade model; only its read-only status reports are enabled.");
        }
    }
}
