using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    private readonly Func<PowerSourceResolver.PowerSourceEvidence> _powerSourceEvidence;
    private const long PerformanceUiHoldMs = 3000;
    private long _performanceModeEditVersion;
    private long _performanceModeSettledVersion;
    private long _performanceModeHoldUntil;
    private BladePerformanceMode? _performanceModeExpected;
    private long _cpuBoostEditVersion;
    private long _cpuBoostSettledVersion;
    private long _cpuBoostHoldUntil;
    private BladeCpuBoostMode? _cpuBoostExpected;
    private long _gpuBoostEditVersion;
    private long _gpuBoostSettledVersion;
    private long _gpuBoostHoldUntil;
    private BladeGpuBoostMode? _gpuBoostExpected;
    private long _maxFanEditVersion;
    private long _maxFanSettledVersion;
    private long _maxFanHoldUntil;
    private BladeMaxFanMode? _maxFanExpected;

    private static bool IsVersionPending(ref long editVersion, ref long settledVersion) =>
        Volatile.Read(ref editVersion) != Volatile.Read(ref settledVersion);

    internal bool IsPerformanceModeUiBusy() =>
        IsVersionPending(ref _performanceModeEditVersion, ref _performanceModeSettledVersion) ||
        Environment.TickCount64 < Volatile.Read(ref _performanceModeHoldUntil);

    internal bool IsCpuBoostUiBusy() =>
        IsVersionPending(ref _cpuBoostEditVersion, ref _cpuBoostSettledVersion) ||
        Environment.TickCount64 < Volatile.Read(ref _cpuBoostHoldUntil);

    internal bool IsGpuBoostUiBusy() =>
        IsVersionPending(ref _gpuBoostEditVersion, ref _gpuBoostSettledVersion) ||
        Environment.TickCount64 < Volatile.Read(ref _gpuBoostHoldUntil);

    internal bool IsMaxFanUiBusy() =>
        IsVersionPending(ref _maxFanEditVersion, ref _maxFanSettledVersion) ||
        Environment.TickCount64 < Volatile.Read(ref _maxFanHoldUntil);

    private bool AcceptsPerformanceModeTelemetry(BladePerformanceMode mode)
    {
        if (IsVersionPending(ref _performanceModeEditVersion, ref _performanceModeSettledVersion))
        {
            return false;
        }
        if (Environment.TickCount64 >= Volatile.Read(ref _performanceModeHoldUntil))
        {
            return true;
        }
        if (_performanceModeExpected != mode)
        {
            return false;
        }
        Volatile.Write(ref _performanceModeHoldUntil, 0);
        return true;
    }

    private bool AcceptsCpuBoostTelemetry(BladeCpuBoostMode mode)
    {
        if (IsVersionPending(ref _cpuBoostEditVersion, ref _cpuBoostSettledVersion))
        {
            return false;
        }
        if (Environment.TickCount64 >= Volatile.Read(ref _cpuBoostHoldUntil))
        {
            return true;
        }
        if (_cpuBoostExpected != mode)
        {
            return false;
        }
        Volatile.Write(ref _cpuBoostHoldUntil, 0);
        return true;
    }

    private bool AcceptsGpuBoostTelemetry(BladeGpuBoostMode mode)
    {
        if (IsVersionPending(ref _gpuBoostEditVersion, ref _gpuBoostSettledVersion))
        {
            return false;
        }
        if (Environment.TickCount64 >= Volatile.Read(ref _gpuBoostHoldUntil))
        {
            return true;
        }
        if (_gpuBoostExpected != mode)
        {
            return false;
        }
        Volatile.Write(ref _gpuBoostHoldUntil, 0);
        return true;
    }

    private bool AcceptsMaxFanTelemetry(BladeMaxFanMode mode)
    {
        if (IsVersionPending(ref _maxFanEditVersion, ref _maxFanSettledVersion))
        {
            return false;
        }
        if (Environment.TickCount64 >= Volatile.Read(ref _maxFanHoldUntil))
        {
            return true;
        }
        if (_maxFanExpected != mode)
        {
            return false;
        }
        Volatile.Write(ref _maxFanHoldUntil, 0);
        return true;
    }

    private long BeginPerformanceModeUi(BladePerformanceMode mode)
    {
        var version = Interlocked.Increment(ref _performanceModeEditVersion);
        _performanceModeExpected = mode;
        Volatile.Write(ref _performanceModeHoldUntil, 0);
        SetPerformanceMode(mode, confirm: false);
        return version;
    }

    private long BeginCpuBoostUi(BladeCpuBoostMode mode)
    {
        var version = Interlocked.Increment(ref _cpuBoostEditVersion);
        _cpuBoostExpected = mode;
        Volatile.Write(ref _cpuBoostHoldUntil, 0);
        SetCpuBoost(mode, confirm: false);
        return version;
    }

    private long BeginGpuBoostUi(BladeGpuBoostMode mode)
    {
        var version = Interlocked.Increment(ref _gpuBoostEditVersion);
        _gpuBoostExpected = mode;
        Volatile.Write(ref _gpuBoostHoldUntil, 0);
        SetGpuBoost(mode, confirm: false);
        return version;
    }

    private long BeginMaxFanUi(BladeMaxFanMode mode)
    {
        var version = Interlocked.Increment(ref _maxFanEditVersion);
        _maxFanExpected = mode;
        Volatile.Write(ref _maxFanHoldUntil, 0);
        SetMaxFan(mode, confirm: false);
        return version;
    }

    private void RestorePerformanceModeUi(long version)
    {
        if (version != Volatile.Read(ref _performanceModeEditVersion))
        {
            return;
        }
        Volatile.Write(ref _performanceModeSettledVersion, version);
        Volatile.Write(ref _performanceModeHoldUntil, 0);
        if (ConfirmedPerformanceMode is { } confirmed)
        {
            SetPerformanceMode(confirmed, confirm: false);
        }
    }

    private void RestoreCpuBoostUi(long version)
    {
        if (version != Volatile.Read(ref _cpuBoostEditVersion))
        {
            return;
        }
        Volatile.Write(ref _cpuBoostSettledVersion, version);
        Volatile.Write(ref _cpuBoostHoldUntil, 0);
        var modes = BladeModelCapabilities.CpuBoostModesFor(_blade._bladeProductId);
        var index = _blade._confirmedBladeCpuBoostIndex;
        if (index >= 0 && index < modes.Count)
        {
            SetCpuBoost(modes[index], confirm: false);
        }
        else
        {
            OnPropertyChanged(nameof(CpuBoostIndex));
            OnPropertyChanged(nameof(CpuBoostText));
        }
    }

    private void RestoreGpuBoostUi(long version)
    {
        if (version != Volatile.Read(ref _gpuBoostEditVersion))
        {
            return;
        }
        Volatile.Write(ref _gpuBoostSettledVersion, version);
        Volatile.Write(ref _gpuBoostHoldUntil, 0);
        var index = _blade._confirmedBladeGpuBoostIndex;
        if (index >= 0 && index < BladeGpuBoostModes.Length)
        {
            SetGpuBoost(BladeGpuBoostModes[index], confirm: false);
        }
        else
        {
            OnPropertyChanged(nameof(GpuBoostIndex));
            OnPropertyChanged(nameof(GpuBoostText));
        }
    }

    private void RestoreMaxFanUi(long version)
    {
        if (version != Volatile.Read(ref _maxFanEditVersion))
        {
            return;
        }
        Volatile.Write(ref _maxFanSettledVersion, version);
        Volatile.Write(ref _maxFanHoldUntil, 0);
        SetMaxFan(_blade._confirmedBladeMaxFanEnabled
            ? BladeMaxFanMode.Enabled : BladeMaxFanMode.Disabled, confirm: false);
    }

    private void CompletePerformanceModeUi(long version, BladePerformanceMode actual, bool visible)
    {
        if (version != Volatile.Read(ref _performanceModeEditVersion))
        {
            _blade.ConfirmPerformanceMode(actual);
            return;
        }
        if (visible)
        {
            SetPerformanceMode(actual);
            _performanceModeExpected = actual;
            Volatile.Write(ref _performanceModeHoldUntil,
                Environment.TickCount64 + PerformanceUiHoldMs);
        }
        else
        {
            _blade.ConfirmPerformanceMode(actual);
        }
        Volatile.Write(ref _performanceModeSettledVersion, version);
    }

    private void CompleteCpuBoostUi(long version, BladeCpuBoostMode actual)
    {
        if (version != Volatile.Read(ref _cpuBoostEditVersion))
        {
            _blade.ConfirmCpuBoost(actual);
            return;
        }
        SetCpuBoost(actual);
        _cpuBoostExpected = actual;
        Volatile.Write(ref _cpuBoostHoldUntil, Environment.TickCount64 + PerformanceUiHoldMs);
        Volatile.Write(ref _cpuBoostSettledVersion, version);
    }

    private void CompleteGpuBoostUi(long version, BladeGpuBoostMode actual)
    {
        if (version != Volatile.Read(ref _gpuBoostEditVersion))
        {
            _blade.ConfirmGpuBoost(actual);
            return;
        }
        SetGpuBoost(actual);
        _gpuBoostExpected = actual;
        Volatile.Write(ref _gpuBoostHoldUntil, Environment.TickCount64 + PerformanceUiHoldMs);
        Volatile.Write(ref _gpuBoostSettledVersion, version);
    }

    private void CompleteMaxFanUi(long version, BladeMaxFanMode actual)
    {
        if (version != Volatile.Read(ref _maxFanEditVersion))
        {
            _blade._confirmedBladeMaxFanEnabled = actual == BladeMaxFanMode.Enabled;
            return;
        }
        SetMaxFan(actual);
        _maxFanExpected = actual;
        Volatile.Write(ref _maxFanHoldUntil, Environment.TickCount64 + PerformanceUiHoldMs);
        Volatile.Write(ref _maxFanSettledVersion, version);
    }

    internal PowerSourceKind CurrentPowerSource => _powerSourceEvidence().Kind;

    internal PowerSourceResolver.PowerSourceEvidence CurrentPowerSourceEvidence => _powerSourceEvidence();

    /// <summary>
    /// Asks the user to accept the cooling risk before HyperBoost is written without a
    /// Razer Cooling Pad. The UI owns the dialog, so the ViewModel stays headless.
    /// </summary>
    internal void SetPadlessHyperBoostConfirmation(Func<Task<bool>> confirmation) =>
        _confirmPadlessHyperBoost = confirmation;

    internal void SetPadlessHyperBoostAccepted(bool accepted) =>
        _padlessHyperBoostAccepted = accepted;

    private async Task<bool> ConfirmPadlessHyperBoostAsync()
    {
        if (_confirmPadlessHyperBoost is not { } confirmation)
        {
            return true;
        }

        return await confirmation();
    }

    /// <summary>
    /// Renders the adapter wattage report for the diagnostic log, so a refused
    /// HyperBoost shows which reading the decision was made on.
    /// </summary>
    private static string DescribeAdapterPower(BladeAdapterPowerSnapshot? adapterPower) =>
        adapterPower is null
            ? "not reported"
            : $"level {adapterPower.ActualLevel}/{adapterPower.RecommendedLevel}, " +
              $"watts {adapterPower.ActualWatts?.ToString() ?? "?"}/" +
              $"{adapterPower.RecommendedWatts?.ToString() ?? "?"}";

    public async Task ApplyPerformanceModeAsync(CancellationToken cancellationToken = default)
    {
        var modes = _blade.PerformanceModes;
        if (!CanWritePerformanceMode || PerformanceModeIndex < 0 || PerformanceModeIndex >= modes.Count)
        {
            return;
        }

        var requested = modes[PerformanceModeIndex];
        var version = BeginPerformanceModeUi(requested);
        await _performanceModeWrites.Enqueue(
            token => ApplyPerformanceModeCoreAsync(requested, activeMode: null, version, token),
            cancellationToken);
    }

    internal Task<bool> ApplyActivePerformanceModeAsync(BladePerformanceMode mode, CancellationToken cancellationToken)
    {
        var version = Interlocked.Increment(ref _performanceModeEditVersion);
        _performanceModeExpected = mode;
        Volatile.Write(ref _performanceModeHoldUntil, 0);
        return _performanceModeWrites.Enqueue(
            token => ApplyPerformanceModeCoreAsync(mode, mode, version, token),
            cancellationToken);
    }

    internal async Task WaitForPerformanceModeIdleAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _performanceModeWrites.WaitForIdleAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> ApplyPerformanceModeCoreAsync(
        BladePerformanceMode requested,
        BladePerformanceMode? activeMode,
        long version,
        CancellationToken cancellationToken)
    {
        var modes = _blade.PerformanceModes;
        if (!CanWritePerformanceMode ||
            !modes.Contains(requested))
        {
            _diagnosticLog.TryWrite(
                "blade-performance",
                $"Performance apply skipped: canWrite={CanWritePerformanceMode}, " +
                $"canSet={CanSetPerformanceMode}, " +
                $"index={PerformanceModeIndex}, count={modes.Count}, " +
                $"productId=0x{_blade._bladeProductId:X4}.");
            RestorePerformanceModeUi(version);
            return false;
        }

        if (activeMode is not null && !CanApplyPerformanceModeFromTray(requested))
        {
            SetDeviceOperationError(AppStrings.Text("BladeHyperboostPowerSource"));
            RestorePerformanceModeUi(version);
            return false;
        }
        if (requested == BladePerformanceMode.Hyperboost &&
            !BladeModelCapabilities.IsHyperBoostAvailable(_blade._bladeProductId))
        {
            _diagnosticLog.TryWrite(
                "blade-performance",
                $"HyperBoost refused: productId=0x{_blade._bladeProductId:X4}, " +
                $"adapter={DescribeAdapterPower(LastTelemetry?.BladeAdapterPower)}.");
            RestorePerformanceModeUi(version);
            SetDeviceOperationError(AppStrings.Text("BladeHyperboostUnsupportedModel"));
            return false;
        }
        // HyperBoost is a preset that only holds on the supplied adapter. On battery or
        // a lower-wattage supply the EC throttles straight back, so refuse it here rather
        // than writing a mode the hardware cannot sustain.
        if (requested == BladePerformanceMode.Hyperboost &&
            !PowerSourceResolver.IsVerifiedFullPower(CurrentPowerSourceEvidence))
        {
            _diagnosticLog.TryWrite(
                "blade-performance",
                $"HyperBoost refused: power={CurrentPowerSource}, adapter=" +
                $"{DescribeAdapterPower(LastTelemetry?.BladeAdapterPower)}.");
            RestorePerformanceModeUi(version);
            SetDeviceOperationError(AppStrings.Text("BladeHyperboostPowerSource"));
            return false;
        }
        if (requested == BladePerformanceMode.Hyperboost &&
            HyperboostNeedsCoolingPadWarning &&
            !_padlessHyperBoostAccepted &&
            !await ConfirmPadlessHyperBoostAsync())
        {
            _diagnosticLog.TryWrite(
                "blade-performance",
                "HyperBoost declined: the cooling-pad disclaimer was dismissed.");
            RestorePerformanceModeUi(version);
            return false;
        }
        var applied = false;
        await RunDeviceOperationAsync(AppStrings.Text("Text_98C30F5D"), async () =>
        {
            if (version != Volatile.Read(ref _performanceModeEditVersion))
            {
                return;
            }

            if (activeMode is null && !IsSelectedPerformancePowerActive)
            {
                await BladePerformanceProfileEdit.SaveModeAsync(EditablePerformanceProfile, (byte)requested,
                    SaveProfileAsync, cancellationToken, AppStrings.Text("Text_CC12A6F5"));
                SetPerformanceMode(requested, confirm: false);
                Volatile.Write(ref _performanceModeSettledVersion, version);
                RefreshPerformanceEditor();
                applied = true;
                return;
            }

            var previousMode = ConfirmedPerformanceMode;
            var enteringHyperBoost = BladeModelCapabilities.RequiresAutomaticFanControl(
                _blade._bladeProductId, requested);
            if (enteringHyperBoost)
            {
                // HyperBoost's EC preset owns the fans. Stop any fixed/curve owner before
                // the mode write, and hand them back to Automatic instead of restoring a
                // Manual target that the preset rejects.
                var stopError = await _fan().StopAsync("hyperboost-entry", restoreAutomatic: true);
                if (stopError is not null) throw new InvalidOperationException(stopError);
            }

            var target = activeMode is not null
                ? CurrentPowerOverrides?.Blade ?? GetActiveProfile().Global.Blade
                : EditablePerformanceProfile;
            var previousFan = (target.FanMode, target.FanTargetRpm, target.FanCurve);
            BladePerformanceMode actual;
            try
            {
                actual = await _deviceTelemetryReader.SetBladePerformanceModeAsync(
                    ActiveDescriptors, requested, cancellationToken, _bladeCoolingPadConnected);
            }
            catch
            {
                if (enteringHyperBoost && BladeDescriptor is { } stoppedBlade &&
                    previousMode is { } priorMode &&
                    !BladeModelCapabilities.RequiresAutomaticFanControl(
                        _blade._bladeProductId, priorMode))
                {
                    // The reader restored the previous mode; bring back the fan owner we
                    // suspended for the failed switch.
                    var restart = await _fan().ApplyProfileAsync(
                        stoppedBlade, CurrentPowerSource, CancellationToken.None,
                        effectivePerformanceMode: priorMode);
                    if (restart.Error is not null)
                    {
                        _diagnosticLog.TryWrite("blade-fan",
                            $"Fan control restart after failed HyperBoost switch failed: {restart.Error}");
                    }
                }
                throw;
            }

            var leavingHyperBoost = previousMode is { } fromMode &&
                BladeModelCapabilities.RequiresAutomaticFanControl(
                    _blade._bladeProductId, fromMode);
            CompletePerformanceModeUi(version, actual, visible: true);
            if (!BladeModelCapabilities.RequiresAutomaticFanControl(
                    _blade._bladeProductId, actual))
            {
                await _fan().ReapplyAfterPerformanceModeChangeAsync(cancellationToken);
            }
            var clearedFan = ClearFixedFanWhenLeavingCustom(actual, target);
            // The EC applies the mode's own levels when the fan write touches the mode
            // byte, so the profile's Custom levels must be the last write of the switch.
            await ReapplyCustomPowerLevelsAsync(cancellationToken);
            try
            {
                await BladePerformanceProfileEdit.SaveModeAsync(target, (byte)actual, SaveProfileAsync,
                    cancellationToken, AppStrings.Text("Text_CC12A6F5"));
            }
            catch
            {
                (target.FanMode, target.FanTargetRpm, target.FanCurve) = previousFan;
                RequestDeviceRefresh();
                throw;
            }
            if (clearedFan && ReferenceEquals(target, EditablePerformanceProfile)) _fan().ClearPendingMode();
            if (leavingHyperBoost && BladeDescriptor is { } resumedBlade &&
                !BladeModelCapabilities.RequiresAutomaticFanControl(
                    _blade._bladeProductId, actual))
            {
                // The runtime was suspended when HyperBoost took ownership; restore the
                // profile's saved fixed speed or curve now that the preset has left.
                var resumed = await _fan().ApplyProfileAsync(
                    resumedBlade, CurrentPowerSource, cancellationToken,
                    effectivePerformanceMode: actual);
                if (resumed.Error is not null) throw new InvalidOperationException(resumed.Error);
            }
            RequestDeviceRefresh();
            applied = actual == requested;
            if (version == Volatile.Read(ref _performanceModeEditVersion))
                PerformanceModeChangedByUser?.Invoke(actual);
        }, cancellationToken, () => RestorePerformanceModeUi(version));
        return applied;
    }

    /// <summary>
    /// Drops a stored fixed fan target when the model leaves Custom mode. The 028C EC
    /// stores a target in Balanced/Silent but keeps following its own curve, so the
    /// profile would otherwise carry a value the firmware ignores.
    /// </summary>
    private bool ClearFixedFanWhenLeavingCustom(BladePerformanceMode mode, BladeProfileSettings target)
    {
        if (mode == BladePerformanceMode.Custom ||
            BladeModelCapabilities.RequiresAutomaticFanControl(_blade._bladeProductId, mode) ||
            !BladeModelCapabilities.FixedFanRequiresCustomMode(_blade._bladeProductId) ||
            target.ResolvedFanControlMode is null or BladeFanControlMode.Automatic)
        {
            return false;
        }

        // Keep the configured curve so switching back to Custom can restore it.
        target.FanControlMode = BladeFanControlMode.Automatic;
        target.FanMode = (byte)BladeFanMode.Automatic;
        target.FanTargetRpm = null;
        return true;
    }

    public async Task ApplyCpuBoostAsync(CancellationToken cancellationToken = default)
    {
        var cpuBoostModes = BladeModelCapabilities.CpuBoostModesFor(_blade._bladeProductId);
        if (!CanSetCpuBoost || CpuBoostIndex < 0 ||
            CpuBoostIndex >= cpuBoostModes.Count)
        {
            return;
        }

        var requested = cpuBoostModes[CpuBoostIndex];
        var version = BeginCpuBoostUi(requested);
        var target = EditablePerformanceProfile;
        await _cpuBoostWrites.Enqueue(
            token => WriteCpuBoostAsync(requested, target, version, token),
            cancellationToken);
    }

    private async Task<bool> WriteCpuBoostAsync(
        BladeCpuBoostMode requested,
        BladeProfileSettings target,
        long version,
        CancellationToken cancellationToken)
    {
        var applied = false;
        await _performanceModeWrites.WaitForIdleAsync(cancellationToken);
        await RunDeviceOperationAsync("CPU Boost", async () =>
        {
            if (version != Volatile.Read(ref _cpuBoostEditVersion))
            {
                return;
            }
            var previous = target.CpuBoostMode;
            var actual = await _deviceTelemetryReader.SetBladeCpuBoostModeAsync(
                ActiveDescriptors, requested, cancellationToken);
            CompleteCpuBoostUi(version, actual);
            target.CpuBoostMode = (byte)actual;
            if (!await SaveProfileAsync(cancellationToken))
            {
                if (target.CpuBoostMode == (byte)actual)
                {
                    target.CpuBoostMode = previous;
                }
                throw new InvalidOperationException(AppStrings.Text("Text_A257CB56"));
            }
            applied = true;
        }, cancellationToken, () => RestoreCpuBoostUi(version));
        return applied;
    }

    public async Task ApplyGpuBoostAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSetGpuBoost || GpuBoostIndex < 0 || GpuBoostIndex >= BladeGpuBoostModes.Length)
        {
            return;
        }

        var requested = BladeGpuBoostModes[GpuBoostIndex];
        var version = BeginGpuBoostUi(requested);
        var target = EditablePerformanceProfile;
        await _gpuBoostWrites.Enqueue(
            token => WriteGpuBoostAsync(requested, target, version, token),
            cancellationToken);
    }

    private async Task<bool> WriteGpuBoostAsync(
        BladeGpuBoostMode requested,
        BladeProfileSettings target,
        long version,
        CancellationToken cancellationToken)
    {
        var applied = false;
        await _performanceModeWrites.WaitForIdleAsync(cancellationToken);
        await RunDeviceOperationAsync("GPU Boost", async () =>
        {
            if (version != Volatile.Read(ref _gpuBoostEditVersion))
            {
                return;
            }
            var previous = target.GpuBoostMode;
            var actual = await _deviceTelemetryReader.SetBladeGpuBoostModeAsync(
                ActiveDescriptors, requested, cancellationToken);
            CompleteGpuBoostUi(version, actual);
            target.GpuBoostMode = (byte)actual;
            if (!await SaveProfileAsync(cancellationToken))
            {
                if (target.GpuBoostMode == (byte)actual)
                {
                    target.GpuBoostMode = previous;
                }
                throw new InvalidOperationException(AppStrings.Text("Text_AB07F412"));
            }
            applied = true;
        }, cancellationToken, () => RestoreGpuBoostUi(version));
        return applied;
    }

    /// <summary>
    /// The EC re-applies the mode's stored levels when the performance byte is
    /// written. Entering Custom must re-send the levels the profile names, or the
    /// machine keeps the EC preset instead of the user's setting.
    /// </summary>
    private async Task ReapplyCustomPowerLevelsAsync(CancellationToken cancellationToken)
    {
        if (!IsCustomMode)
        {
            return;
        }

        var blade = ActiveDescriptors.FirstOrDefault(device =>
            DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        var profile = blade is null
            ? EditablePerformanceProfile
            : ProfileResolver.Resolve(Profile, blade, CurrentPowerSource).Blade;
        if (!_blade.SupportsCpuBoost)
        {
            return;
        }

        var failures = new List<string>();
        if (profile.CpuBoostMode is byte rawCpu &&
            Enum.IsDefined(typeof(BladeCpuBoostMode), rawCpu))
        {
            try
            {
                var actual = await _deviceTelemetryReader.SetBladeCpuBoostModeAsync(
                    ActiveDescriptors, (BladeCpuBoostMode)rawCpu, cancellationToken);
                if (AcceptsCpuBoostTelemetry(actual))
                {
                    SetCpuBoost(actual);
                }
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                failures.Add($"CPU level: {exception.Message}");
            }
        }

        if (profile.GpuBoostMode is byte rawGpu &&
            Enum.IsDefined(typeof(BladeGpuBoostMode), rawGpu))
        {
            try
            {
                var actual = await _deviceTelemetryReader.SetBladeGpuBoostModeAsync(
                    ActiveDescriptors, (BladeGpuBoostMode)rawGpu, cancellationToken);
                if (AcceptsGpuBoostTelemetry(actual))
                {
                    SetGpuBoost(actual);
                }
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                failures.Add($"GPU level: {exception.Message}");
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"The performance mode changed, but the custom power levels could not be replayed: {string.Join("; ", failures)}.");
        }
    }

    public async Task ApplyMaxFanAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSetMaxFan)
        {
            return;
        }

        var requested = MaxFanEnabled ? BladeMaxFanMode.Enabled : BladeMaxFanMode.Disabled;
        var version = BeginMaxFanUi(requested);
        var target = EditablePerformanceProfile;
        await _maxFanWrites.Enqueue(
            async token =>
            {
                var applied = false;
                await _performanceModeWrites.WaitForIdleAsync(token);
                await RunDeviceOperationAsync("Max Fan", async () =>
                {
                    if (version != Volatile.Read(ref _maxFanEditVersion))
                    {
                        return;
                    }

                    // Max Fan lives in the Custom performance card, so it follows the performance
                    // power profile the same way the performance mode itself does. Writing the
                    // global slot would silently drop a per-power-source setting.
                    if (!IsSelectedPerformancePowerActive)
                    {
                        await BladePerformanceProfileEdit.SaveMaxFanAsync(target, (byte)requested,
                            SaveProfileAsync, token, AppStrings.Text("Text_CC12A6F5"));
                        SetMaxFan(requested, confirm: false);
                        Volatile.Write(ref _maxFanSettledVersion, version);
                        applied = true;
                        return;
                    }

                    var edit = new BladeFanProfileEdit(target);
                    try
                    {
                        if (requested == BladeMaxFanMode.Enabled)
                        {
                            await PrepareFanForMaxFanAsync(token);
                        }

                        var actual = await _deviceTelemetryReader.SetBladeMaxFanModeAsync(
                            ActiveDescriptors, requested, token);
                        CompleteMaxFanUi(version, actual);
                        if (requested == BladeMaxFanMode.Enabled)
                        {
                            target.FanControlMode = BladeFanControlMode.Automatic;
                            target.FanMode = (byte)BladeFanMode.Automatic;
                            target.FanTargetRpm = null;
                        }
                        target.MaxFanMode = (byte)actual;
                        if (!await SaveProfileAsync(token))
                        {
                            throw new InvalidOperationException(AppStrings.Text("Text_AB07F412"));
                        }
                    }
                    catch
                    {
                        edit.Restore();
                        RequestDeviceRefresh();
                        throw;
                    }

                    RequestDeviceRefresh();
                    applied = true;
                }, token, () => RestoreMaxFanUi(version));
                return applied;
            }, cancellationToken);
    }

    /// <summary>
    /// Max Fan and a manual target share the same fan owner. Release curve/fixed
    /// control and write Automatic before the Max Fan bit so a stale Manual state
    /// cannot make the switch refuse until another performance-mode write.
    /// </summary>
    private async Task PrepareFanForMaxFanAsync(CancellationToken cancellationToken)
    {
        var stopError = await _fan().StopAsync("max-fan");
        if (stopError is not null)
        {
            throw new InvalidOperationException(stopError);
        }

        var actual = await _deviceTelemetryReader.SetBladeFanAsync(
            ActiveDescriptors,
            BladeFanMode.Automatic,
            null,
            null,
            cancellationToken);
        ApplyFanTelemetry(actual.Mode, null, actual.TargetRpm, CurrentFanCpuRpm, CurrentFanGpuRpm, performanceRead: true);
    }

    /// <summary>
    /// Called by the fan workspace while it holds the device-operation gate. A curve or
    /// fixed target cannot share the Custom-mode Max Fan bit.
    /// </summary>
    internal async Task DisableMaxFanForFanControlAsync(CancellationToken cancellationToken)
    {
        if (!_blade.SupportsMaxFan || !_blade._bladeMaxFanEnabled)
        {
            return;
        }

        var actual = await _deviceTelemetryReader.SetBladeMaxFanModeAsync(
            ActiveDescriptors,
            BladeMaxFanMode.Disabled,
            cancellationToken);
        SetMaxFan(actual);
    }

    internal async Task CyclePerformanceModeAsync(CancellationToken cancellationToken = default)
    {
        var modes = _blade.PerformanceModes;
        if (!CanWritePerformanceMode || _blade._confirmedBladePerformanceModeIndex < 0 ||
            _blade._confirmedBladePerformanceModeIndex >= modes.Count)
        {
            await RunDeviceOperationAsync(AppStrings.Text("Text_98C30F5D"), () =>
                throw new InvalidOperationException(AppStrings.Text("Text_2263C356")),
                cancellationToken, null);
            return;
        }

        var cycleModes = _bladePerformanceCycleModes;
        // The shortcut cycle has no place to ask for the cooling-risk
        // confirmation, so it skips HyperBoost unless the pad is connected, the
        // user already accepted the pad-less warning, and the adapter can feed it.
        if (!BladeModelCapabilities.IsHyperBoostAvailable(
                _blade._bladeProductId) ||
            !PowerSourceResolver.IsVerifiedFullPower(CurrentPowerSourceEvidence) ||
            (HyperboostNeedsCoolingPadWarning && !_padlessHyperBoostAccepted))
        {
            cycleModes = [.. cycleModes.Where(mode => mode != BladePerformanceMode.Hyperboost)];
            if (cycleModes.Count == 0)
            {
                cycleModes = [BladePerformanceMode.Performance];
            }
        }

        cycleModes = [.. cycleModes.Where(modes.Contains)];
        if (cycleModes.Count == 0)
        {
            cycleModes = [modes[0]];
        }

        var previousMode = modes[_blade._confirmedBladePerformanceModeIndex];
        var visibleMode = PerformanceModeIndex >= 0 && PerformanceModeIndex < modes.Count
            ? modes[PerformanceModeIndex]
            : previousMode;
        var nextMode = BladePerformanceModeCycle.GetNext(visibleMode, modes, cycleModes);
        PerformanceModeIndex = modes.ToList().IndexOf(nextMode);
        // Paint the switch before the write: the EC answers in ~100 ms and the
        // shortcut must not feel like a blocking call.
        var version = BeginPerformanceModeUi(nextMode);
        await _performanceModeWrites.Enqueue(
            async token =>
            {
                var applied = false;
                await RunDeviceOperationAsync(AppStrings.Text("Text_98C30F5D"), async () =>
        {
            if (version != Volatile.Read(ref _performanceModeEditVersion))
            {
                return;
            }
            if (!CanWritePerformanceMode || _blade._confirmedBladePerformanceModeIndex < 0)
            {
                throw new InvalidOperationException(AppStrings.Text("Text_2263C356"));
            }

            var priorMode = ConfirmedPerformanceMode ??
                throw new InvalidOperationException(AppStrings.Text("Text_2263C356"));
            var enteringHyperBoost = BladeModelCapabilities.RequiresAutomaticFanControl(
                _blade._bladeProductId, nextMode);
            if (enteringHyperBoost)
            {
                var stopError = await _fan().StopAsync("hyperboost-entry", restoreAutomatic: true);
                if (stopError is not null) throw new InvalidOperationException(stopError);
            }
            var target = CurrentPowerOverrides?.Blade ?? GetActiveProfile().Global.Blade;
            var previousFan = (target.FanMode, target.FanTargetRpm, target.FanCurve);
            BladePerformanceMode actual;
            try
            {
                actual = await _deviceTelemetryReader.SetBladePerformanceModeFastAsync(
                    ActiveDescriptors,
                    nextMode,
                    token,
                    _bladeCoolingPadConnected);
            }
            catch
            {
                if (enteringHyperBoost && BladeDescriptor is { } stoppedBlade &&
                    !BladeModelCapabilities.RequiresAutomaticFanControl(
                        _blade._bladeProductId, priorMode))
                {
                    var restart = await _fan().ApplyProfileAsync(
                        stoppedBlade, CurrentPowerSource, CancellationToken.None,
                        effectivePerformanceMode: priorMode);
                    if (restart.Error is not null)
                    {
                        _diagnosticLog.TryWrite("blade-fan",
                            $"Fan control restart after failed HyperBoost shortcut failed: {restart.Error}");
                    }
                }
                throw;
            }

            var leavingHyperBoost = BladeModelCapabilities.RequiresAutomaticFanControl(
                _blade._bladeProductId, priorMode);
            CompletePerformanceModeUi(version, actual, visible: true);
            if (!BladeModelCapabilities.RequiresAutomaticFanControl(
                    _blade._bladeProductId, actual))
            {
                await _fan().ReapplyAfterPerformanceModeChangeAsync(token);
            }
            var clearedFan = ClearFixedFanWhenLeavingCustom(actual, target);
            await ReapplyCustomPowerLevelsAsync(cancellationToken);
            try
            {
                await BladePerformanceProfileEdit.SaveModeAsync(target, (byte)actual, SaveProfileAsync,
                    token, AppStrings.Text("Text_CC12A6F5"));
            }
            catch
            {
                (target.FanMode, target.FanTargetRpm, target.FanCurve) = previousFan;
                throw;
            }
            if (clearedFan && ReferenceEquals(target, EditablePerformanceProfile)) _fan().ClearPendingMode();
            if (leavingHyperBoost && BladeDescriptor is { } resumedBlade &&
                !BladeModelCapabilities.RequiresAutomaticFanControl(
                    _blade._bladeProductId, actual))
            {
                var resumed = await _fan().ApplyProfileAsync(
                    resumedBlade, CurrentPowerSource, token,
                    effectivePerformanceMode: actual);
                if (resumed.Error is not null) throw new InvalidOperationException(resumed.Error);
            }
            if (version == Volatile.Read(ref _performanceModeEditVersion))
            {
                PerformanceModeChangedByUser?.Invoke(actual);
            }
            applied = true;
                }, token, () => RestorePerformanceModeUi(version));
                return applied;
            }, cancellationToken);
    }

    internal async Task ToggleGamingModeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSetGamingMode)
        {
            return;
        }

        await RunDeviceOperationAsync(AppStrings.Text("Text_EED40F9C"), async () =>
        {
            var current = _blade._bladeGameModeState is byte state && state != 2
                ? state
                : throw new InvalidOperationException(AppStrings.Text("Text_06C879B7"));
            var actual = await SetGameModeCoreAsync(
                current == 0,
                cancellationToken);
            SetGameMode(actual);
            GamingModeChangedByUser?.Invoke(actual.GameMode != 0);
        }, cancellationToken);
    }

    public async Task ApplyGamingModeAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!CanSetGamingMode)
        {
            return;
        }

        await RunDeviceOperationAsync(AppStrings.Text("Text_EED40F9C"), async () =>
        {
            var actual = await SetGameModeCoreAsync(
                enabled,
                cancellationToken);
            SetGameMode(actual);
            RequestDeviceRefresh();
            GamingModeChangedByUser?.Invoke(actual.GameMode != 0);
        }, cancellationToken, () =>
            GameModeEnabled = _blade._bladeGameModeState != 0);
    }

    private async Task<BladeGameModeTelemetry> SetGameModeCoreAsync(
        bool enabled,
        CancellationToken cancellationToken)
    {
        try
        {
            var previousProfileValue = Profile.Global.Blade.GamingModeEnabled;
            var previousEnabled = _blade._bladeGameModeState != 0;
            var actual = await _deviceTelemetryReader.SetBladeGameModeAsync(
                ActiveDescriptors,
                enabled,
                cancellationToken);
            // The next live read is this write's echo; a rejected write must not
            // toast the old state back at the user.
            _gameModeUserWriteAt = Environment.TickCount64;
            Profile.Global.Blade.GamingModeEnabled = actual.GameMode != 0;
            try
            {
                if (await SaveProfileAsync(cancellationToken))
                {
                    return actual;
                }
                throw new InvalidOperationException(AppStrings.Text("GamingModeProfileSaveFailed"));
            }
            catch
            {
                Profile.Global.Blade.GamingModeEnabled = previousProfileValue;
                await _deviceTelemetryReader.SetBladeGameModeAsync(
                    ActiveDescriptors,
                    previousEnabled,
                    CancellationToken.None);
                throw;
            }
        }
        catch (NotSupportedException)
        {
            _blade._bladeGameModeWriteSupported = false;
            OnPropertyChanged(nameof(CanSetGamingMode));
            OnPropertyChanged(nameof(CanApplyGamingMode));
            OnPropertyChanged(nameof(GamingModeVisibility));
            throw;
        }
    }
}
