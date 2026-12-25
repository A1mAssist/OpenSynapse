using System.Diagnostics;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    // Only 0D:90 confirms a preset. Keep it with the connection, not the editable sliders.
    private readonly Dictionary<RazerCoolingPadFixedMode, int> _confirmedPresetRpms = [];
    private byte? _lastModeOwner;

    internal int PresetRpmOrDefault(RazerCoolingPadFixedMode mode) =>
        _confirmedPresetRpms.GetValueOrDefault(mode, RazerCoolingPadProtocol.RpmFor(mode));

    /// <summary>Reads the Synapse owner's 0D:90 record (owner 1).</summary>
    public Task<RazerCoolingPadCoolingMode> ReadCoolingModeAsync(
        CancellationToken cancellationToken = default) =>
        ReadCoolingModeAsync(RazerCoolingPadProtocol.CoolingModeOwnerSynapse, cancellationToken);

    /// <summary>
    /// Reads one owner's 0D:90 record. Owner 0 is firmware-owned, owner 1 is the
    /// Synapse/OpenSynapse record. Mode 0/1/2 are the three shared-speed presets,
    /// 3/4/5 are firmware curves and 6 is off. The physical fan-speed button changes
    /// the running target without updating either owner record.
    /// </summary>
    public async Task<RazerCoolingPadCoolingMode> ReadCoolingModeAsync(
        byte owner,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await QueryAsync(
                RazerCoolingPadProtocol.CreateGetCoolingModeRequest(owner),
                "read cooling mode",
                cancellationToken).ConfigureAwait(false);
            var state = RazerCoolingPadProtocol.ParseCoolingMode(response, owner);
            if (owner == RazerCoolingPadProtocol.CoolingModeOwnerSynapse && state.ModeId <= 2)
            {
                var mode = (RazerCoolingPadFixedMode)state.ModeId;
                var range = RazerCoolingPadProtocol.FixedPresetRange(mode);
                if (state.Rpm >= range.MinimumRpm && state.Rpm <= range.MaximumRpm)
                    _confirmedPresetRpms[mode] = state.Rpm;
            }

            return state;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException(
                $"Cooling pad cooling-mode read failed: {exception.Message}", exception);
        }
    }

    public Task<RazerCoolingPadCoolingMode> SetFixedModeAsync(
        RazerCoolingPadFixedMode mode,
        CancellationToken cancellationToken = default) =>
        SetFixedModeAsync(mode, RazerCoolingPadProtocol.RpmFor(mode), cancellationToken);

    public Task<RazerCoolingPadCoolingMode> SetFixedModeAsync(
        RazerCoolingPadFixedMode mode,
        int targetRpm,
        CancellationToken cancellationToken = default) =>
        SetFixedModeAsync(mode, targetRpm, null, cancellationToken);

    internal Task<RazerCoolingPadCoolingMode> SetFixedModeAsync(
        RazerCoolingPadFixedMode mode, int targetRpm, FanState? previous, CancellationToken cancellationToken) =>
        SetCoolingModeCoreAsync(
            (byte)mode,
            RazerCoolingPadProtocol.OwnerFor(mode),
            RazerCoolingPadProtocol.UnitsFor(mode, targetRpm),
            $"fixed mode {mode} {RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, targetRpm)} RPM",
            previous, cancellationToken);

    /// <summary>
    /// The physical button handoff uses the firmware owner, matching the original
    /// Razer software's Low/Mid/High entries in the six-position cycle.
    /// </summary>
    public Task<RazerCoolingPadCoolingMode> SetFixedModeFromButtonCycleAsync(
        RazerCoolingPadFixedMode mode,
        int targetRpm,
        CancellationToken cancellationToken = default) =>
        SetFixedModeFromButtonCycleAsync(mode, targetRpm, null, cancellationToken);

    internal Task<RazerCoolingPadCoolingMode> SetFixedModeFromButtonCycleAsync(
        RazerCoolingPadFixedMode mode, int targetRpm, FanState? previous, CancellationToken cancellationToken) =>
        SetCoolingModeCoreAsync(
            (byte)mode,
            RazerCoolingPadProtocol.CoolingModeOwnerFirmware,
            RazerCoolingPadProtocol.UnitsFor(mode, targetRpm),
            $"button cycle fixed mode {mode} {RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, targetRpm)} RPM",
            previous, cancellationToken);

    public Task<RazerCoolingPadCoolingMode> SetSmartModeAsync(
        RazerCoolingPadSmartMode mode,
        CancellationToken cancellationToken = default) =>
        SetSmartModeAsync(mode, null, cancellationToken);

    internal Task<RazerCoolingPadCoolingMode> SetSmartModeAsync(
        RazerCoolingPadSmartMode mode, FanState? previous, CancellationToken cancellationToken) =>
        SetCoolingModeCoreAsync(
            (byte)mode, 0, 0, $"smart mode {mode}", previous, cancellationToken, verifySpeedUnits: false);

    internal readonly record struct FanState(RazerCoolingPadCoolingMode? Mode, int? Target)
    {
        internal bool CanRestore => Mode is { } mode && RazerCoolingPadService.CanRestore(mode) &&
            (Target is >= RazerCoolingPadProtocol.MinimumRpm and <= RazerCoolingPadProtocol.MaximumRpm ||
             mode.ModeId is 2 or 6 && mode.Rpm == Target);
    }

    internal async Task<FanState> ReadFanStateAsync(CancellationToken cancellationToken, bool checkFirmware = true)
    {
        int? target = null;
        try { target = await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (IsExpected(error))
        {
            _diagnostic?.Invoke($"cooling pad previous target unavailable: {error.Message}");
        }

        if (target == 0 || _lastModeOwner == 0 || (_lastModeOwner is null && checkFirmware))
        {
            try
            {
                var firmware = await ReadCoolingModeAsync(0, cancellationToken).ConfigureAwait(false);
                // Firmware record 6 can remain present while a physical gear is running.
                if (firmware.ModeId is 3 or 4 or 5
                    ? target is > 0 and <= RazerCoolingPadProtocol.MaximumRpm
                    : firmware.Rpm == target && CanRestore(firmware))
                    return new(firmware, target);
            }
            catch (Exception error) when (IsExpected(error))
            {
                _diagnostic?.Invoke($"cooling pad firmware mode unavailable: {error.Message}");
            }
        }
        try { return new(await ReadCoolingModeAsync(cancellationToken).ConfigureAwait(false), target); }
        catch (Exception error) when (IsExpected(error))
        {
            _diagnostic?.Invoke($"cooling pad previous preset unavailable: {error.Message}");
            return new(null, target);
        }
    }

    public Task<RazerCoolingPadCoolingMode> SetSmartModeFromButtonCycleAsync(
        RazerCoolingPadSmartMode mode,
        CancellationToken cancellationToken = default) =>
        SetSmartModeAsync(mode, cancellationToken);

    private async Task<RazerCoolingPadCoolingMode> SetCoolingModeCoreAsync(
        byte modeId,
        byte owner,
        byte speedUnits,
        string label,
        FanState? previous,
        CancellationToken cancellationToken,
        bool verifySpeedUnits = true)
    {
        // Validate the frame before reading the device.
        var request = RazerCoolingPadProtocol.CreateSetCoolingModeRequest(modeId, owner, speedUnits);
        var (original, target) = previous ?? await ReadFanStateAsync(cancellationToken, owner == 0).ConfigureAwait(false);
        if (modeId == (byte)RazerCoolingPadFixedMode.Off &&
            (target is null || target > RazerCoolingPadProtocol.MaximumRpm &&
                (original is not { ModeId: (byte)RazerCoolingPadFixedMode.High } || original.Value.Rpm != target)))
            throw new InvalidOperationException("Cannot stop the fan without a recoverable previous target.");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await QueryAsync(request, label, cancellationToken).ConfigureAwait(false);
            var actual = await WaitForCoolingModeAsync(
                owner, modeId, speedUnits, verifySpeedUnits, label, cancellationToken).ConfigureAwait(false);
            // Owner 0 can already say Off while the physical fan is running.
            if (modeId == (byte)RazerCoolingPadFixedMode.Off)
                await WaitForTargetRpmAsync(0, label, SpeedReadbackAttempts, SpeedReadbackBudget, cancellationToken).ConfigureAwait(false);

            _diagnostic?.Invoke($"cooling pad {label} set (readback {actual.ModeId}/{actual.Rpm} RPM)");
            return actual;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            if (!HyperBoostActive && (original is not null || target is not null))
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    await RestoreFanAsync(original, target, cleanup.Token).ConfigureAwait(false);
                }
                catch (Exception restoreException) when (IsExpected(restoreException) || restoreException is OperationCanceledException)
                {
                    _diagnostic?.Invoke(
                        $"cooling pad {label} restore failed: {restoreException.Message}");
                    if (exception is not OperationCanceledException)
                        throw new InvalidOperationException($"Cooling pad {label} update failed: {exception.Message}; restore failed: {restoreException.Message}", exception);
                }
            }

            if (exception is OperationCanceledException) throw;
            throw new InvalidOperationException(
                $"Cooling pad {label} update failed: {exception.Message}", exception);
        }
    }

    // 0D:90 can still describe a preset after a direct 0D:01 write. Restore the
    // preset first, then the independent Fan1 setpoint, never a sampled rotor speed.
    internal async Task<int> RestoreFanAsync(
        RazerCoolingPadCoolingMode? mode, int? target, CancellationToken cancellationToken)
    {
        Exception? modeFailure = null;
        if (mode is { } previous && CanRestore(previous))
        {
            try
            {
                var restored = await RestoreCoolingModeAsync(previous, cancellationToken).ConfigureAwait(false);
                _diagnostic?.Invoke($"cooling pad verified restored mode {restored.ModeId}/{restored.SpeedUnits}");
            }
            catch (Exception error) when (IsExpected(error) && !HyperBoostActive &&
                target is >= RazerCoolingPadProtocol.MinimumRpm and <= RazerCoolingPadProtocol.MaximumRpm)
            {
                // A rejected preset must not leave Fan1 stopped after an unsuccessful Off.
                modeFailure = error;
            }
            if (target is null)
                return await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
        }

        if (target is not { } rpm) throw new InvalidOperationException("No confirmed cooling pad state to restore.");
        if (rpm is >= RazerCoolingPadProtocol.MinimumRpm and <= RazerCoolingPadProtocol.MaximumRpm)
        {
            if (modeFailure is not null || await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false) != rpm)
                await WriteAndVerifyTargetAsync(RazerCoolingPadProtocol.CreateSetSpeedRequest(rpm),
                    rpm, "restore speed", SpeedReadbackAttempts, SpeedReadbackBudget, cancellationToken).ConfigureAwait(false);
            if (modeFailure is not null)
                throw new InvalidOperationException($"Restored {rpm} RPM but not the cooling mode: {modeFailure.Message}", modeFailure);
            return rpm;
        }

        // Off and >2700 RPM are only valid through their presets.
        return await WaitForTargetRpmAsync(rpm, "restore speed", SpeedReadbackAttempts,
            SpeedReadbackBudget, cancellationToken).ConfigureAwait(false);
    }

    private static bool CanRestore(RazerCoolingPadCoolingMode mode) => mode.ModeId switch
    {
        <= 2 => RazerCoolingPadProtocol.NormalizeFixedPresetRpm((RazerCoolingPadFixedMode)mode.ModeId, mode.Rpm) == mode.Rpm,
        3 or 4 or 5 => mode.Source == 0,
        6 => mode.Source == 0 && mode.SpeedUnits == 0,
        _ => false,
    };

    private async Task<RazerCoolingPadCoolingMode> RestoreCoolingModeAsync(
        RazerCoolingPadCoolingMode previous, CancellationToken cancellationToken = default)
    {
        const string label = "restore cooling mode";
        var smart = previous.ModeId is 3 or 4 or 5;
        var request = smart
            ? RazerCoolingPadProtocol.CreateSetSmartModeRequest((RazerCoolingPadSmartMode)previous.ModeId)
            : RazerCoolingPadProtocol.CreateSetCoolingModeRequest(previous.ModeId, previous.Source, previous.SpeedUnits);
        await QueryAsync(request, label, cancellationToken).ConfigureAwait(false);
        return await WaitForCoolingModeAsync(
            previous.Source, previous.ModeId, previous.SpeedUnits, !smart,
            label, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RazerCoolingPadCoolingMode> WaitForCoolingModeAsync(
        byte owner,
        byte modeId,
        byte speedUnits,
        bool verifySpeedUnits,
        string label,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var samples = 0;
        RazerCoolingPadCoolingMode actual = default;
        while (samples < ModeReadbackAttempts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            actual = await ReadCoolingModeAsync(owner, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            samples++;
            // Firmware owns the speed byte in smart modes. Fixed presets must
            // confirm both the selected mode and its stored units in this owner's record.
            if (actual.ModeId == modeId &&
                (!verifySpeedUnits || actual.SpeedUnits == speedUnits))
            {
                _lastModeOwner = owner;
                return actual;
            }

            if (samples >= ModeReadbackAttempts || Stopwatch.GetElapsedTime(started) >= ModeReadbackBudget)
                break;
            await Task.Delay(ReadbackPollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"Cooling pad {label} readback mismatch: wrote mode {modeId}/{speedUnits} units, " +
            $"read mode {actual.ModeId}/{actual.SpeedUnits} units after {samples} samples.");
    }
}
