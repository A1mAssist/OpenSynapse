using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Runtime facade over the per-family readers. It resolves the admitted devices,
/// runs the readers and merges their results; protocol details live in the readers.
/// </summary>
public sealed partial class RazerDeviceTelemetryReader : IRazerDeviceTelemetryReader
{
    private readonly RazerDeviceResolver _resolver;
    private readonly BladeTelemetryReader _bladeReader;
    private readonly RazerHidTelemetryReader _razerHidReader;
    private readonly ViperTelemetryReader _viperReader;
    private readonly Func<IReadOnlyList<DeviceDescriptor>, Task<bool>> _recoverAfterHyperboost;
    private string? _fanDevicePath;
    private readonly HashSet<byte> _unsupportedFanIds = [];

    public RazerDeviceTelemetryReader()
        : this(new RazerFeatureTransport(), RazerDeviceRegistry.BuiltIn)
    {
    }

    public RazerDeviceTelemetryReader(IRazerFeatureTransport transport)
        : this(transport, RazerDeviceRegistry.BuiltIn)
    {
    }

    internal RazerDeviceTelemetryReader(
        IRazerFeatureTransport transport,
        RazerDeviceRegistry registry,
        Func<bool>? performanceCompatibilityEnabled = null,
        Func<IReadOnlyList<DeviceDescriptor>, Task<bool>>? recoverAfterHyperboost = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(registry);
        _resolver = new RazerDeviceResolver(registry);
        var client = new RazerCapabilityClient(transport);
        _bladeReader = new BladeTelemetryReader(_resolver, client, performanceCompatibilityEnabled);
        _recoverAfterHyperboost = recoverAfterHyperboost ??
            BladeNvidiaPowerCeilingRecovery.TryRecoverAfterHyperboostAsync;
        _razerHidReader = new RazerHidTelemetryReader(_resolver, client);
        _viperReader = new ViperTelemetryReader(_resolver, client);
    }

    public async ValueTask<RazerDeviceTelemetry> ReadAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default,
        bool readLighting = true)
    {
        ArgumentNullException.ThrowIfNull(devices);
        _bladeReader.ResetValidation();
        _razerHidReader.ResetValidation();
        // Viper mapping reads establish their own validation; the periodic
        // telemetry poll must not clear it before the user saves.
        var blade = _resolver.FindReadyBlade(devices);
        var mouse = _resolver.FindReadyDevice(devices, "viper-184");
        var bladeResult = blade is null
            ? null
            : await _bladeReader.ReadAsync(blade, cancellationToken, readLighting);
        var mouseResult = mouse is null
            ? null
            : await _razerHidReader.ReadAsync(mouse, cancellationToken);

        var errors = new List<string>();
        var rejectedCapabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A full read always probes both tachometers, even on the same path.
        _fanDevicePath = blade?.Descriptor.Id;
        _unsupportedFanIds.Clear();
        if (bladeResult is not null)
        {
            CollectBladeErrors(bladeResult.Errors, errors, rejectedCapabilities);
            // The manifest has a single capability for two independent readouts.
            if (_unsupportedFanIds.Contains(BladeThermalProtocol.CpuFanId) &&
                _unsupportedFanIds.Contains(BladeThermalProtocol.GpuFanId))
                rejectedCapabilities.Add(CapabilityIds.CurrentFanRpmGet);
        }
        if (mouseResult is not null)
        {
            errors.AddRange(mouseResult.Errors);
        }

        var telemetry = new RazerDeviceTelemetry(
            bladeResult?.BladeKeyboardBrightness,
            bladeResult?.BladePerformanceMode,
            bladeResult?.BladeFanMode,
            bladeResult?.BladeFanTargetRpm,
            bladeResult?.BladeChargeLimitPercent,
            mouseResult?.BatteryPercent,
            mouseResult?.PollingRateHertz,
            mouseResult?.DpiX,
            mouseResult?.DpiY,
            mouseResult?.IdleSeconds,
            errors,
            DateTimeOffset.UtcNow,
            BladeCpuBoostMode: bladeResult?.BladeCpuBoostMode,
            BladeGpuBoostMode: bladeResult?.BladeGpuBoostMode,
            BladeMaxFanMode: bladeResult?.BladeMaxFanMode,
            BladeCurrentFanCpuRpm: bladeResult?.BladeCurrentFanCpuRpm,
            BladeCurrentFanGpuRpm: bladeResult?.BladeCurrentFanGpuRpm,
            BladeAdvancedFanCpuModeRaw: bladeResult?.BladeAdvancedFanCpuModeRaw,
            BladeAdvancedFanGpuModeRaw: bladeResult?.BladeAdvancedFanGpuModeRaw,
            ViperDpiStages: mouseResult?.DpiStages,
            ViperLowBatteryThresholdRaw: mouseResult?.LowBatteryThresholdRaw,
            BladeLogoMode: bladeResult?.BladeLogoMode,
            BladeLogoEffectRaw: bladeResult?.BladeLogoEffectRaw,
            BladeGameMode: bladeResult?.BladeGameMode,
            BladeGamingModeWritable: bladeResult?.BladeGamingModeWritable ?? false,
            BladeStartupAnimationEnabled: bladeResult?.BladeStartupAnimationEnabled,
            BladeNativeDisplayMode: bladeResult?.BladeNativeDisplayMode,
            BladeSkuHardwareConfiguration: bladeResult?.BladeSkuHardwareConfiguration,
            BladeOneTimeFullChargeEnabled: bladeResult?.BladeOneTimeFullChargeEnabled,
            BladeLocalDimmingEnabled: bladeResult?.BladeLocalDimmingEnabled,
            BladeCpuPowerBoostEnabled: bladeResult?.BladeCpuPowerBoostEnabled,
            BladeKeyboardEffect: bladeResult?.BladeKeyboardEffect,
            BladeFnKeyMultimediaPrimary: bladeResult?.BladeFnKeyMultimediaPrimary,
            BladeMcuVersion: bladeResult?.BladeMcuVersion,
            BladeAdapterPower: bladeResult?.BladeAdapterPower,
            BladeAutoSleepEnabled: bladeResult?.BladeAutoSleepEnabled,
            BladeTimeToDim: bladeResult?.BladeTimeToDim,
            BladeIndicatorLedEnabled: bladeResult?.BladeIndicatorLedEnabled,
            BladeGpuCardDetection: bladeResult?.BladeGpuCardDetection,
            BladeAutoSleepWritable: bladeResult?.BladeAutoSleepWritable ?? false,
            BladeTimeToDimWritable: bladeResult?.BladeTimeToDimWritable ?? false,
            BladeIndicatorLedWritable: bladeResult?.BladeIndicatorLedWritable ?? false,
            BladeGpuCardDetectionWritable: bladeResult?.BladeGpuCardDetectionWritable ?? false,
            ViperWirelessLinkDown: mouseResult?.WirelessLinkDown ?? false,
            BladeFanRange: bladeResult?.BladeFanRange,
            BladeHidContended: bladeResult?.EndpointContended ?? false,
            BladeLightingSuspended: bladeResult?.BladeLightingSuspended ?? false,
            BladeLightingHardwareControlDisabled:
                bladeResult?.BladeLightingHardwareControlDisabled ?? false,
            BladeVcLed: bladeResult?.BladeVcLed)
        {
            BladeCpuTachometerUnsupported = _unsupportedFanIds.Contains(BladeThermalProtocol.CpuFanId),
            BladeGpuTachometerUnsupported = _unsupportedFanIds.Contains(BladeThermalProtocol.GpuFanId),
            BladeFanModeRaw = bladeResult?.BladeFanModeRaw,
            BladeFanModeConflict = errors.Contains(BladeCapabilityErrors.FanZonesFanMismatch),
            BladePerformanceModeConflict = errors.Contains(BladeCapabilityErrors.FanZonesPerformanceMismatch),
        };

        var capabilitySummaries = new Dictionary<string, DeviceCapabilitySummary>(
            StringComparer.OrdinalIgnoreCase);
        var declaredCapabilities = new Dictionary<string, IReadOnlySet<string>>(
            StringComparer.OrdinalIgnoreCase);
        if (blade is not null)
        {
            var capabilities = blade.Manifest.Capabilities.Keys
                .Where(capability => !rejectedCapabilities.Contains(capability))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            declaredCapabilities[blade.Descriptor.Id] = capabilities;
            capabilitySummaries[blade.Descriptor.Id] =
                DeviceCapabilitySummaryCalculator.Calculate(
                    blade.Descriptor,
                    telemetry,
                    capabilities);
        }
        if (mouse is not null)
        {
            capabilitySummaries[mouse.Descriptor.Id] =
                DeviceCapabilitySummaryCalculator.Calculate(mouse.Descriptor, telemetry);
        }
        return telemetry with
        {
            CapabilitySummaries = capabilitySummaries,
            DeclaredCapabilities = declaredCapabilities,
        };
    }

    public ValueTask<RazerDeviceLiveTelemetry> ReadLiveAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default,
        bool readLighting = true) => ReadLiveAsync(devices, cancellationToken, readLighting, readBladeSettings: false);

    public async ValueTask<RazerDeviceLiveTelemetry> ReadLiveAsync(
        IReadOnlyList<DeviceDescriptor> devices, CancellationToken cancellationToken,
        bool readLighting, bool readBladeSettings)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var blade = _resolver.FindReadyBlade(devices);
        var mouse = _resolver.FindReadyDevice(devices, "viper-184");
        if (!StringComparer.OrdinalIgnoreCase.Equals(_fanDevicePath, blade?.Descriptor.Id))
        {
            _fanDevicePath = blade?.Descriptor.Id;
            _unsupportedFanIds.Clear();
        }
        var bladeResult = blade is null
            ? null
            : await _bladeReader.ReadLiveAsync(
                blade, cancellationToken,
                readCpuFan: !_unsupportedFanIds.Contains(BladeThermalProtocol.CpuFanId),
                readGpuFan: !_unsupportedFanIds.Contains(BladeThermalProtocol.GpuFanId),
                readLighting: readLighting, readSettings: readBladeSettings);
        var mouseResult = mouse is null
            ? null
            : await _razerHidReader.ReadLiveAsync(mouse, cancellationToken);

        var errors = new List<string>();
        if (bladeResult is not null)
        {
            CollectBladeErrors(bladeResult.Errors, errors);
        }
        if (mouseResult is not null)
        {
            errors.AddRange(mouseResult.Errors);
        }

        return new RazerDeviceLiveTelemetry(
            bladeResult?.PerformanceMode,
            bladeResult?.FanMode,
            bladeResult?.FanTargetRpm,
            bladeResult?.CurrentFanCpuRpm,
            bladeResult?.CurrentFanGpuRpm,
            bladeResult?.GameMode,
            bladeResult?.Brightness,
            mouseResult?.BatteryPercent,
            mouseResult?.WirelessLinkDown ?? false,
            errors,
            DateTimeOffset.UtcNow,
            bladeResult?.LightingSuspended ?? false)
        {
            BladeSettings = bladeResult?.Settings,
            BladeFanModeRaw = bladeResult?.FanModeRaw,
            BladeCpuTachometerUnsupported = _unsupportedFanIds.Contains(BladeThermalProtocol.CpuFanId),
            BladeGpuTachometerUnsupported = _unsupportedFanIds.Contains(BladeThermalProtocol.GpuFanId),
        };
    }

    private void CollectBladeErrors(
        IReadOnlyList<string> readings, List<string> errors, HashSet<string>? rejectedCapabilities = null)
    {
        foreach (var error in readings)
        {
            if (!BladeCapabilityErrors.TryGetUnsupportedCapability(error, out var capability, out var fanId))
                errors.Add(error);
            else if (fanId is byte id)
                _unsupportedFanIds.Add(id);
            else
                rejectedCapabilities?.Add(capability);
        }
    }

    public ValueTask<byte> SetBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte brightness,
        CancellationToken cancellationToken = default,
        bool verifyReadback = true) =>
        _bladeReader.SetBladeKeyboardBrightnessAsync(
            devices, brightness, cancellationToken, verifyReadback);

    public ValueTask<byte> ReadBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _bladeReader.ReadBladeKeyboardBrightnessAsync(devices, cancellationToken);

    public ValueTask<bool> ReadBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _bladeReader.ReadBladeVcLedAsync(devices, cancellationToken);

    public ValueTask<bool> SetBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeVcLedAsync(devices, enabled, cancellationToken);

    public ValueTask<BladeLighting2023Effect> SetBlade2023KeyboardEffectAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLighting2023Effect effect,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBlade2023KeyboardEffectAsync(devices, effect, cancellationToken);

    public async ValueTask<BladePerformanceMode> SetBladePerformanceModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladePerformanceMode mode,
        CancellationToken cancellationToken = default,
        bool coolingPadConnected = false)
    {
        var (blade, previous, actual) = await _bladeReader
            .SetPerformanceModeWithTransitionAsync(devices, mode, cancellationToken, coolingPadConnected)
            .ConfigureAwait(false);
        // Only the Blade whose EC transition was verified can need the nvpcf restart.
        var target = new[] { blade };
        if (BladeNvidiaPowerCeilingRecovery.ShouldRecoverAfterHyperboost(target, actual, previous))
        {
            await _recoverAfterHyperboost(target).ConfigureAwait(false);
        }

        return actual;
    }

    public ValueTask<BladePerformanceMode> SetBladePerformanceModeFastAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken = default, bool coolingPadConnected = false) =>
        // Only HyperBoost entry needs the verified transition for NVPCF recovery.
        mode == BladePerformanceMode.Hyperboost
            ? SetBladePerformanceModeAsync(devices, mode, cancellationToken, coolingPadConnected)
            : _bladeReader.SetBladePerformanceModeFastAsync(devices, mode, cancellationToken, coolingPadConnected);

    public ValueTask<BladeGameModeTelemetry> SetBladeGameModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeGameModeAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeFnKeyStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool multiFunctionPrimary,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeFnKeyStateAsync(devices, multiFunctionPrimary, cancellationToken);

    public ValueTask<BladeFanControlState> SetBladeFanAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? cpuTargetRpm,
        int? gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeFanAsync(devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> ReadBladeFanControlStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _bladeReader.ReadBladeFanControlStateAsync(devices, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> SetBladeFanTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeFanTargetsAsync(
            devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeFanControlSnapshot> SetBladeFanCurveTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeFanCurveTargetsAsync(
            devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken);

    public ValueTask<BladeCpuBoostMode> SetBladeCpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeCpuBoostMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeCpuBoostModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeGpuBoostMode> SetBladeGpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeGpuBoostMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeGpuBoostModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeMaxFanMode> SetBladeMaxFanModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeMaxFanMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeMaxFanModeAsync(devices, mode, cancellationToken);

    public ValueTask<bool> SetBladeOneTimeFullChargeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeOneTimeFullChargeAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeLocalDimmingAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeLocalDimmingAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeCpuPowerBoostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeCpuPowerBoostAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeStartupAnimationAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeStartupAnimationAsync(devices, enabled, cancellationToken);

    public ValueTask<BladeNativeDisplayMode> SetBladeNativeDisplayModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeNativeDisplayMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeNativeDisplayModeAsync(devices, mode, cancellationToken);

    public ValueTask<BladeDisplayMuxStatus> ReadBladeDisplayMuxStatusAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _bladeReader.ReadBladeDisplayMuxStatusAsync(devices, cancellationToken);

    public ValueTask<BladeDisplayMuxSwitchResult> SetBladeDisplayMuxModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeDisplayMuxMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeDisplayMuxModeAsync(devices, mode, cancellationToken);

    public ValueTask<int> SetBladeChargeLimitAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeChargeLimitAsync(devices, percent, cancellationToken);

    public ValueTask<BladeLogoMode> SetBladeLogoModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLogoMode mode,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeLogoModeAsync(devices, mode, cancellationToken);

    public ValueTask<bool> SetBladeAutoSleepAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeAutoSleepAsync(devices, enabled, cancellationToken);

    public ValueTask<BladeTimeToDimTelemetry> SetBladeTimeToDimAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int seconds,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeTimeToDimAsync(devices, seconds, cancellationToken);

    public ValueTask<bool> SetBladeIndicatorLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeIndicatorLedAsync(devices, enabled, cancellationToken);

    public ValueTask<bool> SetBladeTouchpadStatusAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeTouchpadStatusAsync(devices, enabled, cancellationToken);

    public ValueTask<BladeGpuCardDetectionTelemetry> SetBladeGpuCardDetectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _bladeReader.SetBladeGpuCardDetectionAsync(devices, enabled, cancellationToken);

    public ValueTask<int> SetViperPollingRateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int hertz,
        CancellationToken cancellationToken = default) =>
        _razerHidReader.SetViperPollingRateAsync(devices, hertz, cancellationToken);

    public ValueTask<(int X, int Y)> SetViperDpiAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int x,
        int y,
        CancellationToken cancellationToken = default) =>
        _razerHidReader.SetViperDpiAsync(devices, x, y, cancellationToken);

    public ValueTask<ViperDpiStagesTelemetry> SetViperDpiStagesAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        ViperDpiStagesTelemetry stages,
        CancellationToken cancellationToken = default) =>
        _razerHidReader.SetViperDpiStagesAsync(devices, stages, cancellationToken);

    public ValueTask<int> SetViperIdleSecondsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int seconds,
        CancellationToken cancellationToken = default) =>
        _razerHidReader.SetViperIdleSecondsAsync(devices, seconds, cancellationToken);

    public ValueTask<int> SetViperLowBatteryThresholdAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default) =>
        _razerHidReader.SetViperLowBatteryThresholdAsync(devices, percent, cancellationToken);

    public ValueTask<byte> SetViperBatteryChemistryAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte chemistry,
        CancellationToken cancellationToken = default) =>
        _viperReader.SetViperBatteryChemistryAsync(devices, chemistry, cancellationToken);

    public ValueTask<IReadOnlyList<ViperButtonAssignment>> ReadViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        _viperReader.ReadViperButtonAssignmentsAsync(devices, cancellationToken);

    public ValueTask<ViperButtonAssignment> SetViperButtonAssignmentAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        ViperButtonAssignment assignment,
        CancellationToken cancellationToken = default) =>
        _viperReader.SetViperButtonAssignmentAsync(devices, assignment, cancellationToken);

    public ValueTask<IReadOnlyList<ViperButtonAssignment>> SetViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        IReadOnlyList<ViperButtonAssignment> assignments,
        CancellationToken cancellationToken = default) =>
        _viperReader.SetViperButtonAssignmentsAsync(devices, assignments, cancellationToken);
}
