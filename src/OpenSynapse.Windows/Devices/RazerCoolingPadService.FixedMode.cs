using System.Diagnostics;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    // Only 0D:90 confirms a preset. Keep it with the connection, not the editable sliders.
    private readonly Dictionary<RazerCoolingPadFixedMode, int> _confirmedPresetRpms = [];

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
            if (state.ModeId <= 2)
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
        SetCoolingModeCoreAsync(
            (byte)mode,
            RazerCoolingPadProtocol.CoolingModeOwnerSynapse,
            RazerCoolingPadProtocol.UnitsFor(mode, targetRpm),
            $"fixed mode {mode} {RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, targetRpm)} RPM",
            cancellationToken);

    /// <summary>
    /// The physical button handoff uses the firmware owner, matching the original
    /// Razer software's Low/Mid/High entries in the six-position cycle.
    /// </summary>
    public Task<RazerCoolingPadCoolingMode> SetFixedModeFromButtonCycleAsync(
        RazerCoolingPadFixedMode mode,
        int targetRpm,
        CancellationToken cancellationToken = default) =>
        SetCoolingModeCoreAsync(
            (byte)mode,
            RazerCoolingPadProtocol.CoolingModeOwnerFirmware,
            RazerCoolingPadProtocol.UnitsFor(mode, targetRpm),
            $"button cycle fixed mode {mode} {RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, targetRpm)} RPM",
            cancellationToken,
            captureOriginal: false);

    public Task<RazerCoolingPadCoolingMode> SetSmartModeAsync(
        RazerCoolingPadSmartMode mode,
        CancellationToken cancellationToken = default) =>
        SetCoolingModeCoreAsync(
            (byte)mode, 0, 0, $"smart mode {mode}", cancellationToken, verifySpeedUnits: false);

    /// <summary>
    /// Fast physical-button handoff. The caller already owns the in-memory gear
    /// state, so skip the extra pre-read used by an ordinary UI edit. The mode
    /// write still has to be accepted and read back before the host target is
    /// sent.
    /// </summary>
    public Task<RazerCoolingPadCoolingMode> SetSmartModeFromButtonCycleAsync(
        RazerCoolingPadSmartMode mode,
        CancellationToken cancellationToken = default) =>
        SetCoolingModeCoreAsync(
            (byte)mode, 0, 0, $"button cycle smart mode {mode}", cancellationToken,
            verifySpeedUnits: false, captureOriginal: false);

    private async Task<RazerCoolingPadCoolingMode> SetCoolingModeCoreAsync(
        byte modeId,
        byte owner,
        byte speedUnits,
        string label,
        CancellationToken cancellationToken,
        bool verifySpeedUnits = true,
        bool captureOriginal = true)
    {
        // Validate the frame before reading the device.
        _ = RazerCoolingPadProtocol.CreateSetCoolingModeRequest(modeId, owner, speedUnits);
        RazerCoolingPadCoolingMode? original = null;
        try
        {
            if (captureOriginal)
            {
                try
                {
                    original = await ReadCoolingModeAsync(owner, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke(
                        $"cooling pad {label}: original state unavailable ({exception.Message})");
                }
            }

            await QueryAsync(
                RazerCoolingPadProtocol.CreateSetCoolingModeRequest(modeId, owner, speedUnits),
                label,
                cancellationToken).ConfigureAwait(false);
            var actual = await WaitForCoolingModeAsync(
                owner, modeId, speedUnits, verifySpeedUnits, label, cancellationToken).ConfigureAwait(false);

            _diagnostic?.Invoke($"cooling pad {label} set (readback {actual.ModeId}/{actual.Rpm} RPM)");
            return actual;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (!HyperBoostActive && original is { } restore &&
                (restore.ModeId != modeId ||
                 restore.Source != owner ||
                 (verifySpeedUnits && restore.SpeedUnits != speedUnits)))
            {
                try
                {
                    var restored = await RestoreCoolingModeAsync(restore).ConfigureAwait(false);
                    _diagnostic?.Invoke(
                        $"cooling pad {label} verified restored mode {restored.ModeId}/{restored.SpeedUnits} after a failed update");
                }
                catch (Exception restoreException) when (IsExpected(restoreException))
                {
                    _diagnostic?.Invoke(
                        $"cooling pad {label} restore failed: {restoreException.Message}");
                }
            }

            throw new InvalidOperationException(
                $"Cooling pad {label} update failed: {exception.Message}", exception);
        }
    }

    // 0D:90 can still describe a preset after a direct 0D:01 write. Restore the
    // preset first, then the independent Fan1 setpoint, never a sampled rotor speed.
    internal async Task<int> RestoreFanAsync(
        RazerCoolingPadCoolingMode? mode, int? target, CancellationToken cancellationToken)
    {
        if (mode is { } previous)
        {
            await RestoreCoolingModeAsync(previous, cancellationToken).ConfigureAwait(false);
            if (target is null)
                return await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
        }

        if (target is not { } rpm) throw new InvalidOperationException("No confirmed cooling pad state to restore.");
        if (rpm is >= RazerCoolingPadProtocol.MinimumRpm and <= RazerCoolingPadProtocol.MaximumRpm)
        {
            if (await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false) == rpm) return rpm;
            return await WriteAndVerifyTargetAsync(RazerCoolingPadProtocol.CreateSetSpeedRequest(rpm),
                rpm, "restore speed", SpeedReadbackAttempts, SpeedReadbackBudget, cancellationToken).ConfigureAwait(false);
        }

        // Off and >2700 RPM are only valid through their presets.
        return await WaitForTargetRpmAsync(rpm, "restore speed", SpeedReadbackAttempts,
            SpeedReadbackBudget, cancellationToken).ConfigureAwait(false);
    }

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
