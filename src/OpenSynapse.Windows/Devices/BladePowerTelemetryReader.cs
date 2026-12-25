using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal readonly record struct BladePerformanceTransition(
    DeviceDescriptor Blade, BladePerformanceMode Previous, BladePerformanceMode Actual);

internal sealed partial class BladePowerTelemetryReader
{
    private readonly RazerDeviceResolver _resolver;
    private readonly RazerCapabilityClient _client;
    private readonly BladeValidationState _validation;
    private readonly BladeFanTelemetryReader _fan;
    private readonly Func<bool>? _performanceCompatibilityEnabled;
    private const int ThermalWriteAttempts = 3;

    private static TimeSpan ThermalRetryDelay(int attempt) =>
        TimeSpan.FromMilliseconds((attempt + 1) * 80);

    public BladePowerTelemetryReader(
        RazerDeviceResolver resolver,
        RazerCapabilityClient client,
        BladeValidationState validation,
        BladeFanTelemetryReader fan,
        Func<bool>? performanceCompatibilityEnabled = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _validation = validation ?? throw new ArgumentNullException(nameof(validation));
        _fan = fan ?? throw new ArgumentNullException(nameof(fan));
        _performanceCompatibilityEnabled = performanceCompatibilityEnabled;
    }

    public async ValueTask<BladePerformanceMode> SetBladePerformanceModeAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken = default, bool coolingPadConnected = false) =>
        (await SetPerformanceModeWithTransitionAsync(devices, mode, cancellationToken, coolingPadConnected)).Actual;

    internal ValueTask<BladePerformanceTransition> SetPerformanceModeWithTransitionAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken, bool coolingPadConnected) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladePerformanceModeCoreAsync(devices, mode, cancellationToken, coolingPadConnected), cancellationToken);

    /// <summary>
    /// Shortcut path: send both zones and verify when the original fan status has no writable equivalent.
    /// HyperBoost and compatibility transitions keep the full path for recovery.
    /// </summary>
    public ValueTask<BladePerformanceMode> SetBladePerformanceModeFastAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken = default, bool coolingPadConnected = false) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladePerformanceModeFastCoreAsync(devices, mode, cancellationToken, coolingPadConnected),
            cancellationToken);

    private async ValueTask<BladePerformanceMode> SetBladePerformanceModeFastCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken, bool coolingPadConnected)
    {
        if (mode == BladePerformanceMode.Hyperboost ||
            (mode is BladePerformanceMode.Performance or BladePerformanceMode.Gaming &&
                _performanceCompatibilityEnabled?.Invoke() == true))
        {
            return (await SetBladePerformanceModeCoreAsync(devices, mode, cancellationToken, coolingPadConnected)).Actual;
        }
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade platform control channel is unavailable.");
        BladeTelemetryReader.EnsureControlWritesAdmitted(blade);
        if (!blade.PublishesBladePerformanceMode(mode))
            throw new InvalidOperationException($"Performance mode {mode} is not admitted for Blade PID {blade.Descriptor.ProductId:X4}.");
        RazerCapabilityClient.EnsureValidated(_validation.PerformancePath, blade.Descriptor.Id, "Read the Blade performance mode successfully first.");

        var original = await _fan.ReadThermalStateAsync(blade, cancellationToken);
        // Same fan rule as the full path: a model that pins fixed fans to Custom must
        // hand them back to firmware when it leaves Custom.
        var fanMode = FanCommandForTransition(blade, mode, original);

        try
        {
            for (var attempt = 0; ; attempt++)
            {
                await _fan.WriteThermalZoneAsync(blade, BladeFanProtocol.ZoneCpu, mode, fanMode, cancellationToken);
                await _fan.WriteThermalZoneAsync(blade, BladeFanProtocol.ZoneGpu, mode, fanMode, cancellationToken);
                if (original.Fan.Mode is not null)
                {
                    return mode;
                }
                BladeThermalState? actual = null;
                Exception? readError = null;
                try
                {
                    actual = await _fan.ReadThermalStateAsync(blade, cancellationToken);
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    readError = exception;
                }
                if (readError is null && actual is { } state &&
                    state.PerformanceModeByte == (byte)mode &&
                    original.Fan.MatchesPerformanceWrite(state.Fan, fanMode))
                {
                    return mode;
                }
                if (attempt + 1 >= ThermalWriteAttempts)
                {
                    if (readError is not null) throw readError;
                    throw new InvalidOperationException(
                        $"Performance mode readback mismatch: wrote {mode} / {fanMode}, read {actual!.PerformanceMode} / {actual.Fan}.");
                }
                await Task.Delay(ThermalRetryDelay(attempt), cancellationToken);
            }
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            // Even a cancelled shortcut may already have changed the first zone.
            var restored = await _fan.TryRestoreThermalStateAsync(blade, original);
            throw PerformanceUpdateFailure(exception, restored, original, cancellationToken);
        }
    }

    private async ValueTask<BladePerformanceTransition> SetBladePerformanceModeCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices, BladePerformanceMode mode,
        CancellationToken cancellationToken, bool coolingPadConnected)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade platform control channel is unavailable.");
        BladeTelemetryReader.EnsureControlWritesAdmitted(blade);
        if (!blade.PublishesBladePerformanceMode(mode))
            throw new InvalidOperationException($"Performance mode {mode} is not admitted for Blade PID {blade.Descriptor.ProductId:X4}.");
        RazerCapabilityClient.EnsureValidated(_validation.PerformancePath, blade.Descriptor.Id, "Read the Blade performance mode successfully first.");

        var transitionViaCustom = mode is BladePerformanceMode.Performance or BladePerformanceMode.Gaming &&
            blade.PublishesBladePerformanceMode(BladePerformanceMode.Custom) &&
            _performanceCompatibilityEnabled?.Invoke() == true;
        var original = await _fan.ReadThermalStateAsync(blade, cancellationToken);
        // HyperBoost needs explicit CPU/GPU levels on entry. On exit the EC applies
        // the destination preset's own levels, so do not overwrite them with the old ones.
        var raiseLevels = mode == BladePerformanceMode.Hyperboost && blade.SupportsCpuBoost;
        BladeBoostState? originalBoost = null;
        if (raiseLevels)
        {
            RazerCapabilityClient.EnsureValidated(_validation.BoostPath, blade.Descriptor.Id, "Read the Blade CPU level successfully first.");
            originalBoost = await ReadBoostStateAsync(blade, cancellationToken);
        }
        BladeBoostState? expectedBoost = raiseLevels
            ? new BladeBoostState(
                blade.MaximumCpuBoostMode
                    ?? throw new InvalidOperationException("This Blade model has no admitted CPU level."),
                BladeGpuBoostMode.High)
            : null;

        byte? originalPowerMask = blade.SupportsMaxFan &&
            StringComparer.OrdinalIgnoreCase.Equals(_validation.PowerModePath, blade.Descriptor.Id)
            ? await ReadPowerModeMaskAsync(blade, cancellationToken) : null;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                if (originalPowerMask is not null)
                    await BladePowerTelemetryShared.SetPerformanceMaxFanAsync(_client, blade, enabled: false,
                        mode == BladePerformanceMode.Custom && original.Fan.Mode == BladeFanMode.Automatic, cancellationToken);
                // The 028C EC keeps a stale manual flag when a preset leaves Custom mode, and
                // HyperBoost's preset owns both fans, so those transitions hand them back to
                // the firmware instead of carrying a manual command over.
                var fanMode = FanCommandForTransition(blade, mode, original);
                if (transitionViaCustom)
                {
                    // Some ECs retain the quiet preset's power limits until Custom is entered.
                    await _fan.WriteThermalZoneAsync(blade, BladeFanProtocol.ZoneCpu,
                        BladePerformanceMode.Custom, fanMode, cancellationToken);
                    await _fan.WriteThermalZoneAsync(blade, BladeFanProtocol.ZoneGpu,
                        BladePerformanceMode.Custom, fanMode, cancellationToken);
                }
                await _fan.WriteThermalZoneAsync(blade, 0x01, mode, fanMode, cancellationToken);
                await _fan.WriteThermalZoneAsync(blade, 0x02, mode, fanMode, cancellationToken);

                if (expectedBoost is { } levels)
                {
                    await WriteBoostModeAsync(blade, BladeBoostProtocol.CpuCluster, (byte)levels.Cpu, cancellationToken);
                    await WriteBoostModeAsync(blade, BladeBoostProtocol.GpuCluster, (byte)levels.Gpu, cancellationToken);
                }

                // With the pad attached the pad and the EC own the airflow, so the fans stay
                // on their own curve. Without it the pin is the only thing that keeps the
                // raised budget from turning straight into throttling.
                if (mode == BladePerformanceMode.Hyperboost && !coolingPadConnected)
                {
                    if (originalPowerMask is not null)
                        await BladePowerTelemetryShared.SetPerformanceMaxFanAsync(
                            _client, blade, enabled: true, skip: false, cancellationToken);
                }

                BladeThermalState? actual = null;
                BladeBoostState? actualBoost = null;
                Exception? readError = null;
                try
                {
                    actual = await _fan.ReadThermalStateAsync(blade, cancellationToken);
                    actualBoost = expectedBoost is null
                        ? null
                        : await ReadBoostStateAsync(blade, cancellationToken);
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    readError = exception;
                }
                if (readError is null && actual is { } state &&
                    state.PerformanceModeByte == (byte)mode &&
                    original.Fan.MatchesPerformanceWrite(state.Fan, fanMode) &&
                    (expectedBoost is not { } expected || actualBoost == expected))
                {
                    return new(blade.Descriptor, original.PerformanceMode, state.PerformanceMode);
                }
                if (attempt + 1 >= ThermalWriteAttempts)
                {
                    if (readError is not null) throw readError;
                    throw new InvalidOperationException(
                        $"Performance mode readback mismatch: wrote {mode} / {fanMode}" +
                        (expectedBoost is { } target ? $" / CPU {target.Cpu} / GPU {target.Gpu}" : string.Empty) +
                        $", read {actual!.PerformanceMode} / {actual.Fan}" +
                        (actualBoost is { } read ? $" / CPU {read.Cpu} / GPU {read.Gpu}" : string.Empty) + ".");
                }
                await Task.Delay(ThermalRetryDelay(attempt), cancellationToken);
            }
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await _fan.TryRestoreThermalStateAsync(blade, original);
            if (originalBoost is { } boost)
            {
                restored &= await TryRestoreBoostLevelsAsync(blade, boost);
            }
            if (originalPowerMask is byte mask)
                restored &= await BladePowerTelemetryShared.TryRestoreMaxFanBitAsync(_client, blade, mask);
            throw PerformanceUpdateFailure(exception, restored, original, cancellationToken);
        }
    }

    private static Exception PerformanceUpdateFailure(Exception exception, bool restored,
        BladeThermalState original, CancellationToken cancellationToken)
    {
        var message = $"Performance mode update failed: {exception.Message} " +
            (restored
                ? original.RestorationMessage
                : "Original state restoration failed; check the fan zones and power levels immediately.");
        return exception is OperationCanceledException
            ? new OperationCanceledException(message, exception, cancellationToken)
            : new InvalidOperationException(message, exception);
    }

    private static BladeFanMode FanCommandForTransition(
        ResolvedRazerDevice blade,
        BladePerformanceMode target,
        BladeThermalState original)
    {
        // HyperBoost owns the fans on every model that lists it: entering it and leaving
        // it both need an explicit Automatic command so a stale Manual flag cannot make
        // the EC fall back to a different performance preset during readback.
        if (BladeModelCapabilities.RequiresAutomaticFanControl(blade.Descriptor.ProductId, target) ||
            BladeModelCapabilities.RequiresAutomaticFanControl(blade.Descriptor.ProductId, original.PerformanceMode) ||
            (blade.FixedFanRequiresCustomMode && target != BladePerformanceMode.Custom))
        {
            return BladeFanMode.Automatic;
        }

        return original.FanCommand;
    }

    public ValueTask<bool> SetBladeLocalDimmingAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladeLocalDimmingCoreAsync(devices, enabled, cancellationToken),
            cancellationToken);

    private async ValueTask<bool> SetBladeLocalDimmingCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade Local Dimming control channel is unavailable.");
        RazerCapabilityClient.EnsureValidated(
            _validation.LocalDimmingPath,
            blade.Descriptor.Id,
            "Local Dimming is available only on a confirmed MiniLED panel.");

        var originalMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
        var original = (originalMask & BladePowerModeProtocol.LocalDimmingBit) != 0;
        if (original == enabled)
        {
            return original;
        }

        var expectedMask = enabled
            ? (byte)(originalMask | BladePowerModeProtocol.LocalDimmingBit)
            : (byte)(originalMask & ~BladePowerModeProtocol.LocalDimmingBit);
        try
        {
            await WritePowerModeMaskAsync(blade, expectedMask, cancellationToken);
            var actualMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
            if (actualMask != expectedMask)
            {
                throw new InvalidOperationException(
                    $"Local Dimming readback mismatch: wrote 0x{expectedMask:X2}, read 0x{actualMask:X2}.");
            }

            return enabled;
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestorePowerModeMaskAsync(blade, originalMask);
            var message = "Local Dimming update failed: " + exception.Message + " " +
                (restored ? "The original value was restored." : "Original value restoration failed; check the display settings immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }

            throw new InvalidOperationException(message, exception);
        }
    }

    public ValueTask<bool> SetBladeCpuPowerBoostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladeCpuPowerBoostCoreAsync(devices, enabled, cancellationToken),
            cancellationToken);

    /// <summary>
    /// Power Mode Control bit 0. Synapse calls it `cpuBoost`: it lets the CPU draw more
    /// power while the GPU is idle. 07:0F carries all four bits, so the write is a
    /// read-modify-write and the readback must match the full byte.
    /// </summary>
    private async ValueTask<bool> SetBladeCpuPowerBoostCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade CPU Boost control channel is unavailable.");
        if (!blade.SupportsCpuPowerBoost)
        {
            throw new InvalidOperationException("CPU Boost is not available on this Blade model.");
        }
        RazerCapabilityClient.EnsureValidated(
            _validation.PowerModePath,
            blade.Descriptor.Id,
            "Read the Blade Power Mode Control state successfully first.");

        var originalMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
        var original = (originalMask & BladePowerModeProtocol.CpuPowerBoostBit) != 0;
        if (original == enabled)
        {
            return original;
        }

        var expectedMask = BladePowerModeProtocol.ApplyCpuPowerBoost(originalMask, enabled);
        try
        {
            await WritePowerModeMaskAsync(blade, expectedMask, cancellationToken);
            var actualMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
            if (actualMask != expectedMask)
            {
                throw new InvalidOperationException(
                    $"CPU Boost readback mismatch: wrote 0x{expectedMask:X2}, read 0x{actualMask:X2}.");
            }

            return enabled;
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestorePowerModeMaskAsync(blade, originalMask);
            var message = "CPU Boost update failed: " + exception.Message + " " +
                (restored ? "The original value was restored." : "Original value restoration failed; check the power settings immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }

            throw new InvalidOperationException(message, exception);
        }
    }

    public async ValueTask<BladeGameModeTelemetry> SetBladeGameModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade gaming-mode control channel is unavailable.");
        await _client.QueryBuiltRequestAsync(
            blade,
            CapabilityIds.GamingModeSet,
            BladeSynapsePolicyProtocol.CreateSetGameModeRequest(enabled),
            cancellationToken);
        return new(enabled ? (byte)1 : (byte)0, 0, 0);
    }

    public async ValueTask<bool> SetBladeFnKeyStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool multiFunctionPrimary,
        CancellationToken cancellationToken = default)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade Fn primary-function control channel is unavailable.");
        if (blade.Owns(CapabilityIds.FnKeySwapSet))
        {
            var swapRequest = RazerCapabilityClient.CreateConfiguredRequest(
                blade,
                CapabilityIds.FnKeySwapSet,
                BladeSynapsePolicyProtocol.CreateSetFnKeySwapRequest(multiFunctionPrimary));
            var swapResponse = await _client.QueryAsync(
                blade,
                CapabilityIds.FnKeySwapSet,
                swapRequest.AsMemory(RazerFeatureReport.ArgumentsOffset, swapRequest[6]),
                cancellationToken,
                swapRequest[6]);
            try
            {
                return BladeSynapsePolicyProtocol.ParseFnKeySwap(swapResponse, swapRequest).MultiFunctionPrimary;
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                // Some 023A firmware acknowledges the write without echoing the value.
            }

            if (blade.Owns(CapabilityIds.FnKeySwapGet))
            {
                try
                {
                    var getRequest = RazerCapabilityClient.CreateConfiguredRequest(
                        blade,
                        CapabilityIds.FnKeySwapGet,
                        BladeSynapsePolicyProtocol.CreateGetFnKeySwapRequest());
                    var getResponse = await _client.QueryAsync(
                        blade,
                        CapabilityIds.FnKeySwapGet,
                        getRequest.AsMemory(RazerFeatureReport.ArgumentsOffset, getRequest[6]),
                        cancellationToken,
                        getRequest[6]);
                    return BladeSynapsePolicyProtocol.ParseFnKeySwap(getResponse, getRequest).MultiFunctionPrimary;
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    // The write landed; a slow read-back must not turn it into a failure.
                }
            }

            return multiFunctionPrimary;
        }

        if (!blade.Owns(CapabilityIds.FnKeySet))
        {
            throw new InvalidOperationException(
                "The Fn primary-function control is not available on this Blade model.");
        }

        var builtRequest = BladeSynapsePolicyProtocol.CreateSetFnKeyStateRequest(multiFunctionPrimary);
        var request = RazerCapabilityClient.CreateConfiguredRequest(blade, CapabilityIds.FnKeySet, builtRequest);
        var response = await _client.QueryAsync(
            blade,
            CapabilityIds.FnKeySet,
            request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
            cancellationToken,
            request[6]);
        // 02C6 acknowledges the write even when the EC has not applied it;
        // read the persistent profile back instead of trusting the echo.
        if (blade.Owns(CapabilityIds.FnKeyGet))
        {
            var getRequest = RazerCapabilityClient.CreateConfiguredRequest(
                blade,
                CapabilityIds.FnKeyGet,
                BladeSynapsePolicyProtocol.CreateGetFnKeyStateRequest());
            var getResponse = await _client.QueryAsync(
                blade,
                CapabilityIds.FnKeyGet,
                getRequest.AsMemory(RazerFeatureReport.ArgumentsOffset, getRequest[6]),
                cancellationToken,
                getRequest[6]);
            return BladeSynapsePolicyProtocol.ParseFnKeyState(getResponse, getRequest).MultiFunctionPrimary;
        }

        var state = BladeSynapsePolicyProtocol.ParseFnKeyState(response, request);
        return state.MultiFunctionPrimary;
    }

    public async ValueTask<int> SetBladeChargeLimitAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default)
    {
        var raw = BladePowerTelemetryShared.EncodeChargeLimit(percent);
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade charge control channel is unavailable.");
        RazerCapabilityClient.EnsureValidated(_validation.ChargeLimitPath, blade.Descriptor.Id, "Read the Blade charge limit successfully first.");

        var original = await BladePowerTelemetryShared.ReadChargeLimitAsync(_client, blade, cancellationToken);
        try
        {
            return await BladePowerTelemetryShared.WriteAndReadChargeLimitAsync(
                _client, blade, raw, percent, cancellationToken);
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestoreChargeLimitAsync(blade, original);
            var message = $"Charge limit update failed: {exception.Message} " +
                (restored
                    ? "The original value was restored."
                    : "Original value restoration failed; check the charge limit immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }
            throw new InvalidOperationException(message, exception);
        }
    }

    public async ValueTask<BladeCpuBoostMode> SetBladeCpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeCpuBoostMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var state = await _fan.RunThermalTransactionAsync(() => SetBoostModeAsync(
            devices, BladeBoostProtocol.CpuCluster, (byte)mode, cancellationToken), cancellationToken);
        return state.Cpu;
    }

    public async ValueTask<BladeGpuBoostMode> SetBladeGpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeGpuBoostMode mode,
        CancellationToken cancellationToken = default)
    {
        // Extreme is readable; only Low/Medium/High are admitted user writes.
        if (mode > BladeGpuBoostMode.High)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var state = await _fan.RunThermalTransactionAsync(() => SetBoostModeAsync(
            devices, BladeBoostProtocol.GpuCluster, (byte)mode, cancellationToken), cancellationToken);
        return state.Gpu;
    }

    internal async Task<BladeBoostState> ReadBoostStateAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var cpuResponse = await _client.QueryAsync(
            device,
            CapabilityIds.BoostGet,
            BladeBoostProtocol.CreateGetArguments(BladeBoostProtocol.CpuCluster),
            cancellationToken);
        var gpuResponse = await _client.QueryAsync(
            device,
            CapabilityIds.BoostGet,
            BladeBoostProtocol.CreateGetArguments(BladeBoostProtocol.GpuCluster),
            cancellationToken);

        return new BladeBoostState(
            BladeBoostProtocol.ParseCpu(cpuResponse, BladeBoostProtocol.ProfileId),
            BladeBoostProtocol.ParseGpu(gpuResponse, BladeBoostProtocol.ProfileId));
    }

    private async ValueTask<BladeBoostState> SetBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte cluster,
        byte value,
        CancellationToken cancellationToken)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade Boost control channel is unavailable.");
        RazerCapabilityClient.EnsureValidated(_validation.BoostPath, blade.Descriptor.Id, "Read Blade CPU/GPU Boost successfully first.");
        BladePowerTelemetryShared.EnsureBoostAdmitted(blade, cluster, value);

        var thermal = await _fan.ReadThermalStateAsync(blade, cancellationToken);
        if (thermal.PerformanceMode != BladePerformanceMode.Custom)
        {
            throw new InvalidOperationException("CPU/GPU Boost can only be changed in Custom performance mode.");
        }

        var original = await ReadBoostStateAsync(blade, cancellationToken);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var sameValue = cluster == BladeBoostProtocol.CpuCluster
                    ? (byte)original.Cpu == value
                    : (byte)original.Gpu == value;
                if (attempt == 0 && sameValue)
                {
                    await ReapplyBoostModeAsync(blade, cluster, value, cancellationToken);
                }
                else
                {
                    await WriteBoostModeAsync(blade, cluster, value, cancellationToken);
                }
                BladeBoostState? actual = null;
                Exception? readError = null;
                try
                {
                    actual = await ReadBoostStateAsync(blade, cancellationToken);
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    readError = exception;
                }
                if (readError is null && actual is { } state &&
                    (cluster == BladeBoostProtocol.CpuCluster
                        ? (byte)state.Cpu == value && state.Gpu == original.Gpu
                        : (byte)state.Gpu == value && state.Cpu == original.Cpu))
                {
                    return state;
                }
                if (attempt + 1 >= ThermalWriteAttempts)
                {
                    if (readError is not null) throw readError;
                    throw new InvalidOperationException(
                        $"Boost readback mismatch: wrote cluster {cluster} / value {value}, " +
                        $"read CPU {actual!.Cpu} / GPU {actual.Gpu}.");
                }

                await Task.Delay(ThermalRetryDelay(attempt), cancellationToken);
            }
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestoreBoostStateAsync(blade, original);
            var message = "Boost update failed: " + exception.Message + " " +
                (restored
                    ? "The original value was restored."
                    : "Original value restoration failed; check CPU/GPU Boost immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }
            throw new InvalidOperationException(message, exception);
        }
    }

    /// <summary>
    /// The EC can report a level while still running the previous mode's budget.
    /// Razer forces a transition through another valid level before writing the target,
    /// so a same-value selection takes effect instead of being a no-op.
    /// </summary>
    private async Task ReapplyBoostModeAsync(
        ResolvedRazerDevice blade,
        byte cluster,
        byte value,
        CancellationToken cancellationToken)
    {
        var intermediate = value == (byte)BladeCpuBoostMode.Low
            ? (byte)BladeCpuBoostMode.Medium
            : (byte)BladeCpuBoostMode.Low;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await WriteBoostModeAsync(blade, cluster, intermediate, cancellationToken);
            await Task.Delay(100 << attempt, cancellationToken);
            var read = await ReadBoostStateAsync(blade, cancellationToken);
            var current = cluster == BladeBoostProtocol.CpuCluster
                ? (byte)read.Cpu
                : (byte)read.Gpu;
            if (current != value)
            {
                break;
            }
        }

        await WriteBoostModeAsync(blade, cluster, value, cancellationToken);
    }

    private Task WriteBoostModeAsync(
        ResolvedRazerDevice device,
        byte cluster,
        byte value,
        CancellationToken cancellationToken) =>
        _client.QueryAsync(
            device,
            CapabilityIds.BoostSet,
            BladeBoostProtocol.CreateSetArguments(cluster, value),
            cancellationToken);

    public ValueTask<BladeMaxFanMode> SetBladeMaxFanModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeMaxFanMode mode,
        CancellationToken cancellationToken = default) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladeMaxFanModeCoreAsync(devices, mode, cancellationToken),
            cancellationToken);

    private async ValueTask<BladeMaxFanMode> SetBladeMaxFanModeCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeMaxFanMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade Max Fan control channel is unavailable.");
        BladePowerTelemetryShared.EnsureMaxFanSupported(blade);
        RazerCapabilityClient.EnsureValidated(
            _validation.PowerModePath,
            blade.Descriptor.Id,
            "Read the Blade Max Fan state successfully first.");

        var thermal = await _fan.ReadThermalStateAsync(blade, cancellationToken);
        if (mode == BladeMaxFanMode.Enabled && thermal.PerformanceMode != BladePerformanceMode.Custom)
        {
            throw new InvalidOperationException("Max Fan can only be enabled in Custom performance mode.");
        }
        if (mode == BladeMaxFanMode.Enabled && thermal.Fan.Mode != BladeFanMode.Automatic)
        {
            throw new InvalidOperationException(
                "Select Automatic fans before enabling Max Fan; a fixed fan target conflicts with it.");
        }

        var originalMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
        var original = BladePowerTelemetryShared.ToMaxFanMode(originalMask);
        if (original == mode)
        {
            return original;
        }

        try
        {
            // 07/0F replaces the whole byte. Level bits (CPU Boost, Local Dimming) ride
            // along untouched; a pending one-time-full-charge request is transient, so
            // Max Fan waits until it clears instead of rewriting a bit whose readback
            // cannot be verified.
            var blockingSettings = (byte)(originalMask &
                ~(BladePowerModeProtocol.MaxFanBit |
                  BladePowerModeProtocol.CpuPowerBoostBit |
                  BladePowerModeProtocol.LocalDimmingBit));
            if (blockingSettings != 0)
            {
                throw new InvalidOperationException(
                    $"Max Fan was not changed because a one-time power setting is pending (0x{blockingSettings:X2}).");
            }

            await WriteMaxFanModeAsync(blade, mode, originalMask, cancellationToken);
            var actualMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
            var actual = BladePowerTelemetryShared.ToMaxFanMode(actualMask);
            var expectedMask = mode == BladeMaxFanMode.Enabled
                ? (byte)(originalMask | BladePowerModeProtocol.MaxFanBit)
                : (byte)(originalMask & ~BladePowerModeProtocol.MaxFanBit);
            if (actualMask != expectedMask)
            {
                throw new InvalidOperationException($"Max Fan readback mismatch: wrote {mode}, read {actual}, and other power bits also changed.");
            }

            return actual;
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestoreMaxFanModeAsync(blade, original, originalMask);
            var message = "Max Fan update failed: " + exception.Message + " " +
                (restored ? "The original value was restored." : "Original value restoration failed; check the fan settings immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }
            throw new InvalidOperationException(message, exception);
        }
    }

    public ValueTask<bool> SetBladeOneTimeFullChargeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        _fan.RunThermalTransactionAsync(
            () => SetBladeOneTimeFullChargeCoreAsync(devices, enabled, cancellationToken),
            cancellationToken);

    private async ValueTask<bool> SetBladeOneTimeFullChargeCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade one-time-full-charge control channel is unavailable.");
        RazerCapabilityClient.EnsureValidated(
            _validation.PowerModePath,
            blade.Descriptor.Id,
            "Read the Blade Power Mode Control state successfully first.");
        if (enabled && await BladePowerTelemetryShared.ReadChargeLimitAsync(_client, blade, cancellationToken) == 100)
        {
            throw new InvalidOperationException("One-time full charge is available only when the charge limit is enabled.");
        }

        var originalMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
        var original = (originalMask & BladePowerModeProtocol.OneTimeFullChargeBit) != 0;
        if (original == enabled)
        {
            return original;
        }

        var expectedMask = enabled
            ? (byte)(originalMask | BladePowerModeProtocol.OneTimeFullChargeBit)
            : (byte)(originalMask & ~BladePowerModeProtocol.OneTimeFullChargeBit);
        try
        {
            await WritePowerModeMaskAsync(blade, expectedMask, cancellationToken);
            var actualMask = await ReadPowerModeMaskAsync(blade, cancellationToken);
            if (actualMask != expectedMask)
            {
                throw new InvalidOperationException(
                    $"One-time-full-charge readback mismatch: wrote 0x{expectedMask:X2}, read 0x{actualMask:X2}.");
            }

            return enabled;
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
        {
            var restored = await TryRestorePowerModeMaskAsync(blade, originalMask);
            var message = "One-time-full-charge update failed: " + exception.Message + " " +
                (restored ? "The original value was restored." : "Original value restoration failed; check the charge settings immediately.");
            if (exception is OperationCanceledException)
            {
                throw new OperationCanceledException(message, exception, cancellationToken);
            }
            throw new InvalidOperationException(message, exception);
        }
    }

    internal async Task<byte> ReadPowerModeMaskAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var response = await _client.QueryAsync(
            device, CapabilityIds.PowerModeGet, cancellationToken);
        return BladePowerModeProtocol.ParsePowerModeMask(
            response, RazerCapabilityClient.CreateRequest(device, CapabilityIds.PowerModeGet));
    }

    private Task WriteMaxFanModeAsync(
        ResolvedRazerDevice device,
        BladeMaxFanMode mode,
        byte existingPowerModeMask,
        CancellationToken cancellationToken)
    {
        var request = BladePowerModeProtocol.CreateSetRequest(mode, existingPowerModeMask);
        return _client.QueryBuiltRequestAsync(device, CapabilityIds.PowerModeSet, request, cancellationToken);
    }

    private Task WritePowerModeMaskAsync(
        ResolvedRazerDevice device,
        byte mask,
        CancellationToken cancellationToken) =>
        _client.QueryBuiltRequestAsync(
            device,
            CapabilityIds.PowerModeSet,
            BladePowerModeProtocol.CreateSetPowerModeMaskRequest(mask),
            cancellationToken);

    private async Task<bool> TryRestorePowerModeMaskAsync(
        ResolvedRazerDevice device,
        byte originalMask)
    {
        try
        {
            await WritePowerModeMaskAsync(device, originalMask, CancellationToken.None);
            return await ReadPowerModeMaskAsync(device, CancellationToken.None) == originalMask;
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

    private async Task<bool> TryRestoreMaxFanModeAsync(
        ResolvedRazerDevice device,
        BladeMaxFanMode mode,
        byte originalMask)
    {
        try
        {
            await WriteMaxFanModeAsync(device, mode, originalMask, CancellationToken.None);
            return await ReadPowerModeMaskAsync(device, CancellationToken.None) == originalMask;
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

    private async Task<bool> TryRestoreChargeLimitAsync(
        ResolvedRazerDevice device,
        int percent)
    {
        try
        {
            await BladePowerTelemetryShared.WriteAndReadChargeLimitAsync(
                _client, device, BladePowerTelemetryShared.EncodeChargeLimit(percent),
                percent, CancellationToken.None);
            return true;
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

}
