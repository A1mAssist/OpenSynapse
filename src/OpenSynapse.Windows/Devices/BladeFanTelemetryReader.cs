using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class BladeFanTelemetryReader
{
    private readonly RazerDeviceResolver _resolver;
    private readonly RazerCapabilityClient _client;
    private readonly SemaphoreSlim _thermalTransactionGate = new(1, 1);

    public BladeFanTelemetryReader(RazerDeviceResolver resolver, RazerCapabilityClient client)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    // Both performance and fan controls write the same two EC registers. Keep
    // the pair, its verification and any rollback together across HID requests.
    internal async ValueTask<T> RunThermalTransactionAsync<T>(
        Func<ValueTask<T>> operation,
        CancellationToken cancellationToken)
    {
        await _thermalTransactionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            _thermalTransactionGate.Release();
        }
    }

    public ValueTask<BladeFanControlState> SetBladeFanAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? cpuTargetRpm,
        int? gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        RunThermalTransactionAsync(
            () => SetBladeFanCoreAsync(devices, mode, cpuTargetRpm, gpuTargetRpm, cancellationToken), cancellationToken);

    private async ValueTask<BladeFanControlState> SetBladeFanCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? cpuTargetRpm,
        int? gpuTargetRpm,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        if (mode == BladeFanMode.Manual)
        {
            if (cpuTargetRpm is null)
            {
                throw new ArgumentNullException(nameof(cpuTargetRpm));
            }
            if (gpuTargetRpm is null)
            {
                throw new ArgumentNullException(nameof(gpuTargetRpm));
            }
        }
        else if (cpuTargetRpm is not null || gpuTargetRpm is not null)
        {
            throw new ArgumentException("Automatic fan mode cannot specify a fixed speed.");
        }

        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade fan control channel is unavailable.");
        if (mode == BladeFanMode.Manual &&
            !blade.SupportsFixedFan)
        {
            throw new InvalidOperationException("Fixed fan control is not admitted for this Blade model.");
        }
        var original = await ReadFanTransactionStateAsync(blade, cancellationToken);
        if (mode == BladeFanMode.Manual &&
            BladeModelCapabilities.RequiresAutomaticFanControl(
                blade.Descriptor.ProductId, original.Thermal.PerformanceMode))
        {
            throw new InvalidOperationException(
                "Fixed fan control is not available while HyperBoost is enabled.");
        }
        if (mode == BladeFanMode.Manual)
        {
            // Synapse publishes a different fixed-speed range per performance mode, so the
            // check needs the mode the device is actually in, not a single model range.
            // A captured curve target can sit below the floor; raise it so the restore succeeds.
            cpuTargetRpm = await ClampToModeFloorAsync(blade, original.Thermal.PerformanceMode, cpuTargetRpm!.Value, cancellationToken);
            gpuTargetRpm = await ClampToModeFloorAsync(blade, original.Thermal.PerformanceMode, gpuTargetRpm!.Value, cancellationToken);
            ValidateModelFanTargetRpm(blade, original.Thermal.PerformanceMode, cpuTargetRpm!.Value);
            ValidateModelFanTargetRpm(blade, original.Thermal.PerformanceMode, gpuTargetRpm!.Value);
        }

        var actual = await SetFanTargetsCoreAsync(
            blade,
            mode,
            cpuTargetRpm ?? original.CpuTargetRpm,
            gpuTargetRpm ?? original.GpuTargetRpm,
            writeTargets: mode == BladeFanMode.Manual,
            forceModeWrite: false,
            original,
            cancellationToken);
        return new BladeFanControlState(mode, actual.CpuTargetRpm);
    }

    public async ValueTask<BladeFanControlSnapshot> ReadBladeFanControlStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var blade = _resolver.FindReadyBlade(devices)
            ?? throw new InvalidOperationException("The Blade fan control channel is unavailable.");
        var state = await RunThermalTransactionAsync(
            () => ReadFanTransactionStateAsync(blade, cancellationToken), cancellationToken);
        return state.ToPublic();
    }

    public ValueTask<BladeFanControlSnapshot> SetBladeFanTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        RunThermalTransactionAsync(() => SetBladeFanTargetsCoreAsync(
            devices, mode, cpuTargetRpm, gpuTargetRpm, forceModeWrite: false, cancellationToken), cancellationToken);

    private async Task<BladeFanTransactionState> SetFanTargetsCoreAsync(
        ResolvedRazerDevice blade,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        bool writeTargets,
        bool forceModeWrite,
        BladeFanTransactionState original,
        CancellationToken cancellationToken)
    {
        if (mode == BladeFanMode.Manual &&
            BladeModelCapabilities.RequiresAutomaticFanControl(
                blade.Descriptor.ProductId, original.Thermal.PerformanceMode))
        {
            throw new InvalidOperationException(
                "Manual fan control is not available while HyperBoost is enabled.");
        }

        BladeBoostState? boost = null;
        try
        {
            var requiresCustomMode = blade.FixedFanRequiresCustomMode;
            // The performance byte is written verbatim so a fan change does not also
            // change the performance mode: the named mode can be a widened reading of
            // the byte, and writing the name back would move the machine.
            var performanceModeByte = requiresCustomMode && mode == BladeFanMode.Manual
                ? (byte)BladePerformanceMode.Custom
                : original.Thermal.PerformanceModeByte;
            var modeChanged = original.Thermal.Fan.Mode != mode ||
                original.Thermal.PerformanceModeByte != performanceModeByte ||
                forceModeWrite;
            // A thermal-zone write makes the EC re-apply the mode's own CPU/GPU
            // levels. Synapse re-sends the Custom levels right after the fan mode;
            // do the same so a curve or fixed speed cannot drop the power setting.
            boost = !writeTargets || modeChanged
                ? await CaptureCustomBoostAsync(blade, original, cancellationToken).ConfigureAwait(false)
                : null;

            BladeFanTransactionState? actual = null;
            for (var attempt = 0; ; attempt++)
            {
                if (writeTargets && !modeChanged)
                {
                    // Re-writing the mode resets the EC target and restarts its ramp. In the
                    // steady state only the two speed registers belong on the wire.
                    await WriteFanTargetAsync(
                        blade, BladeFanProtocol.ZoneCpu, cpuTargetRpm, cancellationToken, curveTarget: true);
                    await WriteFanTargetAsync(
                        blade, BladeFanProtocol.ZoneGpu, gpuTargetRpm, cancellationToken, curveTarget: true);
                }
                else if (requiresCustomMode)
                {
                    // The 028C EC only acts on a fixed target after the Custom/manual
                    // mode write, so the mode has to go out first.
                    await WriteThermalZoneAsync(
                        blade, BladeFanProtocol.ZoneCpu, performanceModeByte, mode, cancellationToken);
                    await WriteThermalZoneAsync(
                        blade, BladeFanProtocol.ZoneGpu, performanceModeByte, mode, cancellationToken);
                    if (writeTargets)
                    {
                        await Task.Delay(200, cancellationToken);
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneCpu, cpuTargetRpm, cancellationToken, curveTarget: true);
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneGpu, gpuTargetRpm, cancellationToken, curveTarget: true);
                    }
                }
                else
                {
                    if (writeTargets && !blade.UsesBlade2026ThermalSelector)
                    {
                        // Older 710/671 firmware acts on the target before the mode write.
                        // The final target write below covers models whose mode write resets
                        // the pre-seeded value, which showed up as a 4100 RPM floor on 029F.
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneCpu, cpuTargetRpm, cancellationToken, curveTarget: true);
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneGpu, gpuTargetRpm, cancellationToken, curveTarget: true);
                    }

                    await WriteThermalZoneAsync(
                        blade, BladeFanProtocol.ZoneCpu, performanceModeByte, mode, cancellationToken);
                    await WriteThermalZoneAsync(
                        blade, BladeFanProtocol.ZoneGpu, performanceModeByte, mode, cancellationToken);

                    if (writeTargets)
                    {
                        await Task.Delay(200, cancellationToken);
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneCpu, cpuTargetRpm, cancellationToken, curveTarget: true);
                        await WriteFanTargetAsync(
                            blade, BladeFanProtocol.ZoneGpu, gpuTargetRpm, cancellationToken, curveTarget: true);
                    }
                }

                Exception? readError = null;
                try
                {
                    actual = await ReadFanTransactionStateAsync(blade, cancellationToken);
                }
                catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
                {
                    readError = exception;
                }
                if (readError is null && actual is { } state &&
                    state.Thermal.PerformanceModeByte == performanceModeByte &&
                    state.Thermal.Fan.Mode == mode &&
                    (!writeTargets || (state.CpuTargetRpm == cpuTargetRpm &&
                        state.GpuTargetRpm == gpuTargetRpm)))
                {
                    break;
                }
                if (attempt + 1 >= 3)
                {
                    if (readError is not null) throw readError;
                    throw new InvalidOperationException(
                        $"Fan readback mismatch: wrote 0x{performanceModeByte:X2} / {mode} / CPU {cpuTargetRpm} / GPU {gpuTargetRpm} RPM, " +
                        $"read {actual!.Thermal.PerformanceMode} / {actual.Thermal.Fan} / " +
                        $"CPU {actual.CpuTargetRpm} / GPU {actual.GpuTargetRpm} RPM.");
                }
                await Task.Delay((attempt + 1) * 80, cancellationToken);
            }

            if (!await TryRestoreCustomBoostAsync(blade, boost).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "The fan mode changed but the Blade CPU/GPU levels could not be restored.");
            }

            return actual!;
        }
        catch (Exception operationException)
        {
            var restorationException = await RestoreFanTransactionStateAsync(blade, original);
            await TryRestoreCustomBoostAsync(blade, boost).ConfigureAwait(false);
            if (restorationException is not null)
            {
                throw new AggregateException(
                    "Fixed fan update failed, and the original state could not be restored.",
                    operationException,
                    restorationException);
            }

            var restorationMessage = original.Thermal.Fan.Mode == BladeFanMode.Manual &&
                !CanRestoreCapturedManualState(blade, original)
                    ? "The previous fan setting was released to automatic control."
                    : original.Thermal.RestorationMessage;
            var message = $"Fan update failed: {operationException.Message} {restorationMessage}";

            if (operationException is OperationCanceledException)
            {
                throw new OperationCanceledException(message, operationException, cancellationToken);
            }
            throw new InvalidOperationException(message, operationException);
        }
    }

    internal async Task<BladeThermalState> ReadThermalStateAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var reports = await ReadThermalReportsCoreAsync(device, cancellationToken);
        var performance = RazerFeatureReport.ArgumentsOffset + BladeThermalWire.ValueOffset;
        var fan = RazerFeatureReport.ArgumentsOffset + BladeThermalWire.SetMode.Size - 1;
        var mode = ParsePerformanceMode(reports[0][performance]);
        if (mode != ParsePerformanceMode(reports[1][performance]))
            throw new InvalidOperationException(BladeCapabilityErrors.FanZonesPerformanceMismatch);

        var reading = BladeFanReading.Parse(reports[0][fan]);
        if (reading != BladeFanReading.Parse(reports[1][fan]))
            throw new InvalidOperationException(BladeCapabilityErrors.FanZonesFanMismatch);

        // Every writer needs a restorable snapshot before even the first target,
        // power mask or zone write. Telemetry reads the reports independently.
        return new BladeThermalState(mode, reading, reports[0][performance],
            reading.ControlCommandFor(device.Descriptor.ProductId));
    }

    internal ValueTask<IReadOnlyList<byte[]>> ReadThermalReportsAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken) =>
        RunThermalTransactionAsync(() => ReadThermalReportsCoreAsync(device, cancellationToken), cancellationToken);

    private async ValueTask<IReadOnlyList<byte[]>> ReadThermalReportsCoreAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        // The EC may expose one old zone just after a transition. Discard the
        // whole sample in that case, never combine zones from different polls.
        var offset = RazerFeatureReport.ArgumentsOffset + BladeThermalWire.ValueOffset;
        var fan = RazerFeatureReport.ArgumentsOffset + BladeThermalWire.SetMode.Size - 1;
        for (var attempt = 0; ; attempt++)
        {
            var pair = await ReadThermalPairAsync(device, cancellationToken);
            if (attempt >= 2 || (pair[0][offset] == pair[1][offset] && pair[0][fan] == pair[1][fan]) ||
                pair.Any(report => !Enum.IsDefined((BladePerformanceMode)report[offset]) ||
                                   !BladeFanReading.IsReadable(report[fan])))
            {
                return pair;
            }

            await Task.Delay(75, cancellationToken);
        }
    }

    /// <summary>
    /// Reads the thermal report of both fan zones. The selector comes from the shared
    /// Blade protocol: every audited bundle passes profile 1. The remaining two bytes
    /// are the performance mode and fan-mode response slots.
    /// </summary>
    private async Task<IReadOnlyList<byte[]>> ReadThermalPairAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var profileId = GetThermalProfileId(device);
        var request = RazerCapabilityClient.CreateRequest(device, CapabilityIds.ThermalStateGet);
        var reports = new List<byte[]>(2);
        foreach (var zone in new byte[] { 0x01, 0x02 })
        {
            var response = await _client.QueryAsync(
                device,
                CapabilityIds.ThermalStateGet,
                BladeThermalWire.ModePayload(profileId, zone),
                cancellationToken);
            if (!RazerFeatureReport.IsSuccessfulResponse(request, response, BladeThermalWire.SetMode.Size, allowRemainingPacketsMismatch: true) ||
                response[RazerFeatureReport.DataSizeOffset] > 80)
                throw new InvalidOperationException("Blade returned an invalid performance and fan state report.");

            // Older firmware can leave selectors at 0 instead of echoing the request.
            var profile = response[RazerFeatureReport.ArgumentsOffset + BladeThermalWire.ObjectOffset];
            if (profile != BladeThermalWire.OmittedProfile && profile != profileId)
                throw new InvalidOperationException($"Blade returned the wrong thermal profile: {profile}.");

            var selector = response[RazerFeatureReport.ArgumentsOffset + BladeThermalWire.FanOffset];
            if (selector != BladeThermalWire.OmittedProfile && selector != zone)
            {
                throw new InvalidOperationException($"Blade returned the wrong fan zone: {selector}.");
            }

            reports.Add(response);
        }

        return reports;
    }

    internal static byte GetThermalProfileId(ResolvedRazerDevice device) =>
        BladeFanProtocol.ThermalProfileId;

    internal Task<int> ReadFanTargetRpmAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken,
        BladeFanMode? fanMode = null) =>
        RunThermalTransactionAsync(
            () => ReadFanTargetRpmCoreAsync(device, cancellationToken, fanMode), cancellationToken).AsTask();

    private async ValueTask<int> ReadFanTargetRpmCoreAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken,
        BladeFanMode? fanMode)
    {
        // Query both zones before parsing either one. A model-specific target above
        // the write ceiling must not prevent the second diagnostic read.
        var zones = new[] { BladeFanProtocol.ZoneCpu, BladeFanProtocol.ZoneGpu };
        var classId = GetFanClassId(device);
        var requests = new byte[zones.Length][];
        var responses = new byte[zones.Length][];
        for (var index = 0; index < zones.Length; index++)
        {
            requests[index] = BladeFanProtocol.CreateGetTargetRequest(zones[index], classId);
            responses[index] = await _client.QueryBuiltRequestAsync(
                device, CapabilityIds.FanTargetGet, requests[index], cancellationToken);
        }

        int? rpm = null;
        var maximumRpm = device.MaximumFanTargetRpm;
        // 02C7 also reports its 1600 RPM idle value in automatic mode. Only
        // manual control can make that value a programmed curve target.
        var curveTarget = fanMode == BladeFanMode.Manual &&
            BladeModelCapabilities.MinimumCurveFanTargetRpmFor(device.Descriptor.ProductId) == BladeFanProtocol.MinimumCurveRpm;
        for (var index = 0; index < zones.Length; index++)
        {
            var configured = RazerCapabilityClient.CreateConfiguredRequest(
                device, CapabilityIds.FanTargetGet, requests[index]);
            var current = curveTarget
                ? BladeFanProtocol.ParseCurveTarget(responses[index], zones[index], configured, maximumRpm, classId)
                : BladeFanProtocol.ParseTarget(responses[index], zones[index], configured, maximumRpm, classId);
            // The two zones may hold independent targets. This method serves the
            // single-value telemetry field, so keep the first readable zone and let
            // the transaction path compare each zone against what it wrote.
            rpm ??= current;
        }

        return rpm ?? throw new InvalidOperationException("Blade did not return a fan speed.");
    }

    private async ValueTask<BladeFanTransactionState> ReadFanTransactionStateAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var thermal = await ReadThermalStateAsync(device, cancellationToken);
        var cpuTargetRpm = await ReadFanTargetRpmAsync(
            device, BladeFanProtocol.ZoneCpu, cancellationToken, curveTarget: true);
        var gpuTargetRpm = await ReadFanTargetRpmAsync(
            device, BladeFanProtocol.ZoneGpu, cancellationToken, curveTarget: true);
        // Live RPM is a separate telemetry field. Reading 0D:88 here made a
        // tachometer failure abort a fan write before it was sent.
        return new BladeFanTransactionState(thermal, cpuTargetRpm, gpuTargetRpm);
    }

    private async Task<int> ReadFanTargetRpmAsync(
        ResolvedRazerDevice device,
        byte zone,
        CancellationToken cancellationToken,
        bool curveTarget)
    {
        var classId = GetFanClassId(device);
        var request = BladeFanProtocol.CreateGetTargetRequest(zone, classId);
        var response = await _client.QueryBuiltRequestAsync(
            device, CapabilityIds.FanTargetGet, request, cancellationToken);
        var configured = RazerCapabilityClient.CreateConfiguredRequest(device, CapabilityIds.FanTargetGet, request);
        var maximumRpm = device.MaximumFanTargetRpm;
        return curveTarget
            ? BladeFanProtocol.ParseCurveTarget(response, zone, configured, maximumRpm, classId)
            : BladeFanProtocol.ParseTarget(response, zone, configured, maximumRpm, classId);
    }

    private Task WriteFanTargetAsync(
        ResolvedRazerDevice device,
        byte zone,
        int rpm,
        CancellationToken cancellationToken,
        bool curveTarget = false)
    {
        var classId = GetFanClassId(device);
        var request = curveTarget
            ? BladeFanProtocol.CreateSetCurveTargetRequest(
                zone,
                rpm,
                device.MaximumWritableFanTargetRpm,
                classId)
            : BladeFanProtocol.CreateSetTargetRequest(
                zone,
                rpm,
                device.MaximumWritableFanTargetRpm,
                classId);
        return _client.QueryCommandAsync(
            device,
            CapabilityIds.FanTargetGet,
            0x01,
            request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
            cancellationToken,
            request[6]);
    }

    private async Task<Exception?> RestoreFanTransactionStateAsync(
        ResolvedRazerDevice device,
        BladeFanTransactionState original)
    {
        var errors = new List<Exception>();
        // A captured Manual snapshot can be incomplete (for example GPU target 0 on a
        // firmware transition). Writing that value is rejected before it reaches the
        // wire, and comparing its readback can never succeed. Restore Automatic instead
        // so the EC stays in a safe state and the caller can retry fan control later.
        var restoreManual = CanRestoreCapturedManualState(device, original);
        var expectedThermal = original.Thermal with
        {
            FanCommand = restoreManual ? BladeFanMode.Manual : BladeFanMode.Automatic,
        };

        async Task AttemptAsync(string operation, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                errors.Add(new InvalidOperationException($"{operation} failed: {exception.Message}", exception));
            }
        }

        await AttemptAsync("Restore CPU fan mode", () => WriteThermalZoneAsync(
            device,
            BladeFanProtocol.ZoneCpu,
            expectedThermal.PerformanceModeByte,
            expectedThermal.FanCommand,
            CancellationToken.None));
        await AttemptAsync("Restore GPU fan mode", () => WriteThermalZoneAsync(
            device,
            BladeFanProtocol.ZoneGpu,
            expectedThermal.PerformanceModeByte,
            expectedThermal.FanCommand,
            CancellationToken.None));
        if (restoreManual)
        {
            await Task.Delay(200, CancellationToken.None);
            await AttemptAsync("Restore CPU fan target", () => WriteFanTargetAsync(
            device,
            BladeFanProtocol.ZoneCpu,
            original.CpuTargetRpm,
            CancellationToken.None,
            curveTarget: true));
            await AttemptAsync("Restore GPU fan target", () => WriteFanTargetAsync(
            device,
            BladeFanProtocol.ZoneGpu,
            original.GpuTargetRpm,
            CancellationToken.None,
            curveTarget: true));
        }
        await AttemptAsync("Restore readback", async () =>
        {
            var restored = await ReadFanTransactionStateAsync(device, CancellationToken.None);
            if (!expectedThermal.MatchesRestore(restored.Thermal) ||
                (restoreManual &&
                    (restored.CpuTargetRpm != original.CpuTargetRpm || restored.GpuTargetRpm != original.GpuTargetRpm)))
            {
                var expected = restoreManual
                    ? $"Expected {expectedThermal.FanCommand} / CPU {original.CpuTargetRpm} / GPU {original.GpuTargetRpm} RPM"
                    : $"Expected {expectedThermal.FanCommand} fan mode";
                var actual = restoreManual
                    ? $"read {restored.Thermal.Fan} / CPU {restored.CpuTargetRpm} / GPU {restored.GpuTargetRpm} RPM"
                    : $"read {restored.Thermal.Fan}";
                throw new InvalidOperationException($"{expected}, {actual}.");
            }
        });

        return errors.Count switch
        {
            0 => null,
            1 => errors[0],
            _ => new AggregateException("Restoring the original fixed-fan state produced multiple failures.", errors),
        };
    }

    private static bool IsValidCurveTarget(ResolvedRazerDevice device, int rpm) =>
        rpm >= BladeFanProtocol.MinimumCurveRpm &&
        rpm <= device.MaximumWritableFanTargetRpm &&
        rpm % BladeFanLimits.StepRpm == 0;

    private static bool CanRestoreCapturedManualState(
        ResolvedRazerDevice device,
        BladeFanTransactionState original) =>
        original.Thermal.Fan.Mode == BladeFanMode.Manual &&
        !BladeModelCapabilities.RequiresAutomaticFanControl(
            device.Descriptor.ProductId, original.Thermal.PerformanceMode) &&
        IsValidCurveTarget(device, original.CpuTargetRpm) &&
        IsValidCurveTarget(device, original.GpuTargetRpm);

    internal async Task<int> ReadCurrentFanRpmAsync(
        ResolvedRazerDevice device,
        byte fanId,
        CancellationToken cancellationToken)
    {
        var request = BladeThermalProtocol.CreateGetCurrentSpeedRequest(fanId);
        var response = await _client.QueryBuiltRequestAsync(
            device, CapabilityIds.CurrentFanRpmGet, request, cancellationToken);
        return BladeThermalProtocol.ParseCurrentSpeedRpm(
            response,
            fanId,
            RazerCapabilityClient.CreateConfiguredRequest(device, CapabilityIds.CurrentFanRpmGet, request),
            device.MaximumFanTargetRpm);
    }

    /// <summary>
    /// Rejects a fixed target the exact model does not accept. The 028C EC refuses
    /// anything below its own floor, and both models step the target in 100 RPM units.
    /// </summary>
    private static void ValidateModelFanTargetRpm(
        ResolvedRazerDevice blade,
        BladePerformanceMode performanceMode,
        int rpm)
    {
        var range = blade.GetBladeFanTargetRange(performanceMode);
        var minimum = range.MinimumRpm;
        var maximum = range.MaximumRpm;
        if (rpm < minimum || rpm > maximum || rpm % BladeFanLimits.StepRpm != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rpm),
                $"Blade fixed fan target must be {minimum}..{maximum} RPM in {BladeFanLimits.StepRpm} RPM steps.");
        }
    }

    internal Task WriteThermalZoneAsync(
        ResolvedRazerDevice device,
        byte zone,
        BladePerformanceMode performanceMode,
        BladeFanMode fanMode,
        CancellationToken cancellationToken) =>
        WriteThermalZoneAsync(device, zone, (byte)performanceMode, fanMode, cancellationToken);

    /// <summary>
    /// Writes the performance byte verbatim. Restoring a captured state must not turn a
    /// widened reading back into a different mode.
    /// </summary>
    internal Task WriteThermalZoneAsync(
        ResolvedRazerDevice device,
        byte zone,
        byte rawPerformanceMode,
        BladeFanMode fanMode,
        CancellationToken cancellationToken)
    {
        if (fanMode is not (BladeFanMode.Automatic or BladeFanMode.Manual))
            throw new ArgumentOutOfRangeException(nameof(fanMode));
        if (fanMode == BladeFanMode.Manual &&
            rawPerformanceMode == (byte)BladePerformanceMode.Hyperboost &&
            BladeModelCapabilities.RequiresAutomaticFanControl(
                device.Descriptor.ProductId, BladePerformanceMode.Hyperboost))
        {
            throw new InvalidOperationException(
                "Manual fan control is not available while HyperBoost is enabled.");
        }

        return _client.QueryAsync(
            device,
            CapabilityIds.ThermalStateSet,
            BladeThermalWire.ModePayload(GetThermalProfileId(device), zone, rawPerformanceMode, (byte)fanMode),
            cancellationToken);
    }

    internal async Task<bool> TryRestoreThermalStateAsync(
        ResolvedRazerDevice device,
        BladeThermalState state)
    {
        var restoreFanCommand = BladeModelCapabilities.RequiresAutomaticFanControl(
            device.Descriptor.ProductId, state.PerformanceMode)
                ? BladeFanMode.Automatic
                : state.FanCommand;
        var expected = state with { FanCommand = restoreFanCommand };
        try
        {
            await WriteThermalZoneAsync(
                device, 0x01, expected.PerformanceModeByte, expected.FanCommand, CancellationToken.None);
            await WriteThermalZoneAsync(
                device, 0x02, expected.PerformanceModeByte, expected.FanCommand, CancellationToken.None);
            var restored = await ReadThermalStateAsync(device, CancellationToken.None);
            return expected.MatchesRestore(restored);
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            return false;
        }
    }

    internal static byte GetFanClassId(ResolvedRazerDevice device) =>
        BladeFanProtocol.DefaultClassId;

    internal static BladePerformanceMode ParsePerformanceMode(byte value) => value switch
    {
        0x01 => BladePerformanceMode.Gaming,
        0x00 => BladePerformanceMode.Balanced,
        0x02 => BladePerformanceMode.Performance,
        0x03 => BladePerformanceMode.BatterySaver,
        0x04 => BladePerformanceMode.Custom,
        0x05 => BladePerformanceMode.Silent,
        0x06 => BladePerformanceMode.BalancedDc,
        0x07 => BladePerformanceMode.Hyperboost,
        _ => throw new InvalidOperationException($"Blade returned an unknown performance mode: 0x{value:X2}."),
    };
}
