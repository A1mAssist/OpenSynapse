using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerSeirenParametricEqState(
    byte PresetId,
    byte ProfileId,
    IReadOnlyList<byte> Statuses,
    IReadOnlyList<RazerParametricEqBand> Bands,
    bool HighPassEnabled,
    byte HighPassValue);

public sealed class RazerSeirenParametricEqWriteException : InvalidOperationException
{
    public RazerSeirenParametricEqWriteException(
        string message,
        Exception innerException,
        bool recoverySucceeded,
        string? recoveryError,
        RazerSeirenParametricEqState? previousState)
        : base(message, innerException)
    {
        RecoverySucceeded = recoverySucceeded;
        RecoveryError = recoveryError;
        PreviousState = previousState;
    }

    public bool RecoverySucceeded { get; }
    public string? RecoveryError { get; }
    public RazerSeirenParametricEqState? PreviousState { get; }
}

public sealed partial class RazerHeadsetAudioService
{
    public bool SupportsSeirenV3ProParametricEq =>
        _protocol25Transport is not null && _productId == RazerSeirenV3ProProtocol.ProductId;

    public async Task<RazerSeirenParametricEqState> ReadSeirenV3ProParametricEqAsync(
        CancellationToken cancellationToken = default)
    {
        RequireSeirenV3ProParameterEq();
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _eqGate.Release();
        }
    }

    public async Task<RazerSeirenParametricEqState> SetSeirenV3ProPresetAsync(
        RazerSeirenParametricEqPreset preset,
        CancellationToken cancellationToken = default)
    {
        RequireSeirenV3ProParameterEq();
        var presetId = (byte)preset;
        if (!RazerSeirenV3ProProtocol.IsPreset(presetId))
        {
            throw new ArgumentOutOfRangeException(nameof(preset));
        }

        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
            RazerSeirenParametricEqState? selected = null;

            try
            {
                await SetPresetCoreAsync(presetId, cancellationToken).ConfigureAwait(false);
                selected = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
                // Selecting a preset must not replace the curve already stored in that
                // hardware profile. The vendor setParametricEQ flow still rewrites the
                // selected curve after switching the preset, so reapply the stored bands
                // and status table without changing their values.
                VerifyAppliedState(selected, presetId, null, null, 0);
                await WriteStatusCoreAsync(
                    selected.ProfileId,
                    selected.Statuses.ToArray(),
                    cancellationToken).ConfigureAwait(false);
                foreach (var band in selected.Bands)
                {
                    await WriteBandCoreAsync(band, cancellationToken).ConfigureAwait(false);
                }

                var actual = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
                VerifyAppliedState(
                    actual,
                    presetId,
                    selected.Bands,
                    selected.HighPassEnabled,
                    selected.HighPassValue,
                    selected.Statuses);
                return actual;
            }
            catch (Exception original)
            {
                var recoveryErrors = new List<string>();
                var (restoredPrevious, previousError) = await RestoreSeirenStateCoreAsync(previous)
                    .ConfigureAwait(false);
                if (!restoredPrevious && !string.IsNullOrWhiteSpace(previousError))
                {
                    recoveryErrors.Add(previousError);
                }

                if (selected is not null && selected.ProfileId != previous.ProfileId)
                {
                    var targetRestore = await RestoreSeirenProfileCoreAsync(
                        selected.ProfileId,
                        selected.Statuses,
                        selected.Bands).ConfigureAwait(false);
                    if (!targetRestore.Succeeded && !string.IsNullOrWhiteSpace(targetRestore.Error))
                    {
                        recoveryErrors.Add(
                            $"target profile {selected.ProfileId}: {targetRestore.Error}");
                    }
                }

                var restoredAll = recoveryErrors.Count == 0;
                throw CreateWriteException(
                    original,
                    restoredAll,
                    restoredAll ? null : string.Join("; ", recoveryErrors),
                    previous);
            }
        }
        finally
        {
            _eqGate.Release();
        }
    }

    public async Task<RazerSeirenParametricEqState> SetSeirenV3ProCustomAsync(
        IReadOnlyList<RazerParametricEqBand> bands,
        bool highPassEnabled,
        byte highPassValue,
        CancellationToken cancellationToken = default)
    {
        RequireSeirenV3ProParameterEq();
        ValidateCustomBands(bands);
        RazerSeirenV3ProProtocol.ValidateHighPass(highPassEnabled, highPassValue);
        var ordered = bands.OrderBy(band => band.Index).ToArray();

        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
            return await ApplyProfileStateCoreAsync(
                previous,
                (byte)RazerSeirenParametricEqPreset.Custom,
                RazerSeirenV3ProProtocol.CustomProfile,
                ordered,
                highPassEnabled,
                highPassValue,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _eqGate.Release();
        }
    }

    public async Task<RazerSeirenParametricEqState> SetSeirenV3ProStateAsync(
        byte presetId,
        IReadOnlyList<RazerParametricEqBand> bands,
        bool highPassEnabled,
        byte highPassValue,
        CancellationToken cancellationToken = default,
        IReadOnlyList<byte>? statuses = null)
    {
        RequireSeirenV3ProParameterEq();
        if (!RazerSeirenV3ProProtocol.IsPreset(presetId))
        {
            throw new ArgumentOutOfRangeException(
                nameof(presetId), $"0x{presetId:X2} is not a Seiren V3 Pro preset.");
        }

        RazerSeirenV3ProProtocol.ValidateHighPass(highPassEnabled, highPassValue);
        ArgumentNullException.ThrowIfNull(bands);
        var ordered = bands.OrderBy(band => band.Index).ToArray();
        RazerSeirenV3ProProtocol.ValidateBands(ordered);
        var profile = RazerSeirenV3ProProtocol.ProfileIdForPresetId(presetId);
        if (ordered.Any(band => band.Profile != profile))
        {
            throw new ArgumentOutOfRangeException(
                nameof(bands), $"Seiren preset 0x{presetId:X2} requires profile {profile} bands.");
        }

        byte[]? desiredStatuses = null;
        if (statuses is not null)
        {
            if (statuses.Count != RazerSeirenV3ProProtocol.StatusCount ||
                statuses.Any(status => status is not (0 or 1)))
            {
                throw new ArgumentException(
                    "Seiren parametric EQ status must contain ten values of 0 or 1.",
                    nameof(statuses));
            }

            for (var index = 0; index < ordered.Length; index++)
            {
                if (statuses[index] != ordered[index].BandStatus)
                {
                    throw new ArgumentException(
                        $"Seiren parametric EQ status {index} does not match the saved band.",
                        nameof(statuses));
                }
            }

            desiredStatuses = statuses.ToArray();
        }

        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
            return await ApplyProfileStateCoreAsync(
                previous,
                presetId,
                profile,
                ordered,
                highPassEnabled,
                highPassValue,
                cancellationToken,
                desiredStatuses).ConfigureAwait(false);
        }
        finally
        {
            _eqGate.Release();
        }
    }

    public async Task<RazerSeirenParametricEqState> SetSeirenV3ProCustomBandAsync(
        RazerParametricEqBand band,
        CancellationToken cancellationToken = default)
    {
        RequireSeirenV3ProParameterEq();
        if (band.Profile != RazerSeirenV3ProProtocol.CustomProfile)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), "Custom band writes must use profile 6.");
        }
        RazerSeirenV3ProProtocol.ValidateBand(band);

        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
            if (previous.PresetId != (byte)RazerSeirenParametricEqPreset.Custom)
            {
                throw new InvalidOperationException(
                    "A single Seiren parametric EQ band can only be edited while the Custom preset is active.");
            }

            var previousBand = await ReadBandCoreAsync(
                RazerSeirenV3ProProtocol.CustomProfile, band.Index, cancellationToken)
                .ConfigureAwait(false);
            var (_, originalStatuses) = await ReadStatusCoreAsync(
                RazerSeirenV3ProProtocol.CustomProfile, cancellationToken)
                .ConfigureAwait(false);
            var desiredStatuses = originalStatuses.ToArray();
            desiredStatuses[band.Index] = band.BandStatus;
            var bandChanged = previousBand != band;
            var statusChanged = !originalStatuses.SequenceEqual(desiredStatuses);
            if (!bandChanged && !statusChanged)
            {
                return previous;
            }

            var attemptedBand = false;
            var attemptedStatus = false;
            try
            {
                if (bandChanged)
                {
                    attemptedBand = true;
                    await WriteBandCoreAsync(band, cancellationToken).ConfigureAwait(false);
                }

                if (statusChanged)
                {
                    attemptedStatus = true;
                    await WriteStatusCoreAsync(
                        RazerSeirenV3ProProtocol.CustomProfile,
                        desiredStatuses,
                        cancellationToken).ConfigureAwait(false);
                }

                var actual = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
                if (actual.PresetId != (byte)RazerSeirenParametricEqPreset.Custom ||
                    actual.Bands[band.Index] != band ||
                    actual.Statuses[band.Index] != band.BandStatus)
                {
                    throw new InvalidOperationException(
                        $"Seiren parametric EQ band {band.Index} readback mismatch.");
                }

                return actual;
            }
            catch (Exception original)
            {
                var recoveryErrors = new List<string>();
                if (attemptedBand)
                {
                    try
                    {
                        await WriteBandCoreAsync(previousBand, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        recoveryErrors.Add($"band {band.Index}: {exception.Message}");
                    }
                }

                if (attemptedStatus)
                {
                    try
                    {
                        await WriteStatusCoreAsync(
                            RazerSeirenV3ProProtocol.CustomProfile,
                            originalStatuses,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        recoveryErrors.Add($"status: {exception.Message}");
                    }
                }

                if (recoveryErrors.Count == 0)
                {
                    try
                    {
                        var restoredState = await ReadSeirenCoreAsync(
                            RazerSeirenV3ProProtocol.CustomProfile,
                            CancellationToken.None).ConfigureAwait(false);
                        if (restoredState.PresetId != previous.PresetId ||
                            restoredState.ProfileId != previous.ProfileId ||
                            !restoredState.Bands.SequenceEqual(previous.Bands) ||
                            !restoredState.Statuses.SequenceEqual(previous.Statuses) ||
                            restoredState.HighPassEnabled != previous.HighPassEnabled ||
                            (restoredState.HighPassEnabled &&
                             restoredState.HighPassValue != previous.HighPassValue))
                        {
                            recoveryErrors.Add(
                                "band/status readback did not match the previous state after restore.");
                        }
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        recoveryErrors.Add($"verification: {exception.Message}");
                    }
                }

                var restored = recoveryErrors.Count == 0;
                throw CreateWriteException(
                    original,
                    restored,
                    restored ? null : string.Join("; ", recoveryErrors),
                    previous);
            }
        }
        finally
        {
            _eqGate.Release();
        }
    }

    private async Task<RazerSeirenParametricEqState> ApplyProfileStateCoreAsync(
        RazerSeirenParametricEqState previous,
        byte presetId,
        byte profile,
        IReadOnlyList<RazerParametricEqBand> orderedBands,
        bool highPassEnabled,
        byte highPassValue,
        CancellationToken cancellationToken,
        IReadOnlyList<byte>? desiredStatuses = null)
    {
        var (_, targetStatuses) = await ReadStatusCoreAsync(profile, cancellationToken)
            .ConfigureAwait(false);
        var targetBandsBefore = profile == previous.ProfileId
            ? null
            : await ReadBandsCoreAsync(profile, cancellationToken).ConfigureAwait(false);
        var statuses = desiredStatuses is null
            ? targetStatuses.ToArray()
            : desiredStatuses.ToArray();
        foreach (var band in orderedBands)
        {
            statuses[band.Index] = band.BandStatus;
        }

        try
        {
            // The vendor flow selects the preset before writing the saved bands;
            // writing bands first can be overwritten by the preset load. Our
            // status/band writes run after preset selection and verify the full
            // ten-byte status table on readback.
            await SetPresetCoreAsync(presetId, cancellationToken).ConfigureAwait(false);
            await WriteStatusCoreAsync(profile, statuses, cancellationToken).ConfigureAwait(false);
            foreach (var band in orderedBands)
            {
                await WriteBandCoreAsync(band, cancellationToken).ConfigureAwait(false);
            }

            await WriteHighPassCoreAsync(highPassEnabled, highPassValue, cancellationToken)
                .ConfigureAwait(false);
            var actual = await ReadSeirenCoreAsync(null, cancellationToken).ConfigureAwait(false);
            VerifyAppliedState(
                actual,
                presetId,
                orderedBands,
                highPassEnabled,
                highPassValue,
                statuses);
            return actual;
        }
        catch (Exception original)
        {
            var recoveryErrors = new List<string>();
            var (restored, recoveryError) = await RestoreSeirenStateCoreAsync(previous)
                .ConfigureAwait(false);
            if (!restored && !string.IsNullOrWhiteSpace(recoveryError))
            {
                recoveryErrors.Add(recoveryError);
            }

            if (targetBandsBefore is not null)
            {
                var targetRestore = await RestoreSeirenProfileCoreAsync(
                    profile,
                    targetStatuses,
                    targetBandsBefore).ConfigureAwait(false);
                if (!targetRestore.Succeeded && !string.IsNullOrWhiteSpace(targetRestore.Error))
                {
                    recoveryErrors.Add($"target profile {profile}: {targetRestore.Error}");
                }
            }

            var restoredAll = recoveryErrors.Count == 0;
            throw CreateWriteException(
                original,
                restoredAll,
                restoredAll ? null : string.Join("; ", recoveryErrors),
                previous);
        }
    }

    private async Task<RazerParametricEqBand[]> ReadBandsCoreAsync(
        byte profile,
        CancellationToken cancellationToken)
    {
        var bands = new RazerParametricEqBand[RazerSeirenV3ProProtocol.BandCount];
        for (var index = 0; index < bands.Length; index++)
        {
            bands[index] = await ReadBandCoreAsync(profile, (byte)index, cancellationToken)
                .ConfigureAwait(false);
        }

        return bands;
    }

    private async Task<(bool Succeeded, string? Error)> RestoreSeirenProfileCoreAsync(
        byte profile,
        IReadOnlyList<byte> statuses,
        IReadOnlyList<RazerParametricEqBand> bands)
    {
        var errors = new List<string>();
        try
        {
            await WriteStatusCoreAsync(
                profile,
                statuses.ToArray(),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"status: {exception.Message}");
        }

        foreach (var band in bands)
        {
            try
            {
                await WriteBandCoreAsync(band, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"band {band.Index}: {exception.Message}");
            }
        }

        if (errors.Count == 0)
        {
            try
            {
                var (_, actualStatuses) = await ReadStatusCoreAsync(profile, CancellationToken.None)
                    .ConfigureAwait(false);
                var actualBands = await ReadBandsCoreAsync(profile, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!actualStatuses.SequenceEqual(statuses) ||
                    !actualBands.SequenceEqual(bands))
                {
                    errors.Add("target profile did not match after restore.");
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"verification: {exception.Message}");
            }
        }

        return errors.Count == 0
            ? (true, null)
            : (false, string.Join("; ", errors));
    }

    private async Task<RazerSeirenParametricEqState> ReadSeirenCoreAsync(
        byte? profileOverride,
        CancellationToken cancellationToken)
    {
        var preset = RazerHeadsetAudioProtocol.ReadEqPreset(
            await QueryProtocol25Async(
                transaction => RazerHeadsetAudioProtocol.GetEqPreset(transaction),
                cancellationToken).ConfigureAwait(false));
        if (!RazerSeirenV3ProProtocol.IsPreset(preset))
        {
            throw new InvalidDataException(
                $"Seiren parametric EQ returned unsupported preset 0x{preset:X2}.");
        }

        var profile = profileOverride ??
            RazerSeirenV3ProProtocol.ProfileIdForPresetId(preset);
        var (_, statuses) = await ReadStatusCoreAsync(profile, cancellationToken).ConfigureAwait(false);
        var bands = await ReadBandsCoreAsync(profile, cancellationToken).ConfigureAwait(false);

        var (hpfProfile, hpfState) = RazerHeadsetAudioProtocol.ReadSeirenHighPassFilter(
            await QueryProtocol25Async(
                transaction => RazerHeadsetAudioProtocol.GetSeirenHighPassFilter(
                    transaction, RazerSeirenV3ProProtocol.PresetProfile),
                cancellationToken).ConfigureAwait(false));
        if (hpfProfile != RazerSeirenV3ProProtocol.PresetProfile)
        {
            throw new InvalidDataException(
                $"Seiren HPF returned profile {hpfProfile}, expected {RazerSeirenV3ProProtocol.PresetProfile}.");
        }

        if (hpfState > 5)
        {
            throw new InvalidDataException($"Seiren HPF returned invalid state {hpfState}.");
        }

        return new(
            preset,
            profile,
            statuses,
            bands,
            hpfState != 0,
            hpfState == 0 ? (byte)3 : hpfState);
    }

    private async Task<(byte Profile, byte[] Statuses)> ReadStatusCoreAsync(
        byte profile,
        CancellationToken cancellationToken)
    {
        var response = await QueryProtocol25Async(
            transaction => RazerHeadsetAudioProtocol.GetParametricEqStatus(transaction, profile),
            cancellationToken).ConfigureAwait(false);
        var (actualProfile, statuses) =
            RazerHeadsetAudioProtocol.ReadParametricEqStatus(response);
        if (actualProfile != profile || statuses.Length != RazerSeirenV3ProProtocol.StatusCount)
        {
            throw new InvalidDataException(
                $"Seiren parametric EQ status did not match profile {profile}.");
        }

        if (statuses.Any(status => status is not (0 or 1)))
        {
            throw new InvalidDataException(
                "Seiren parametric EQ status contained a value other than 0 or 1.");
        }

        return (actualProfile, statuses);
    }

    private async Task WriteStatusCoreAsync(
        byte profile,
        byte[] statuses,
        CancellationToken cancellationToken)
    {
        if (statuses.Length != RazerSeirenV3ProProtocol.StatusCount)
        {
            throw new ArgumentException("Seiren parametric EQ status must contain ten bytes.", nameof(statuses));
        }

        if (statuses.Any(status => status is not (0 or 1)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(statuses), "Seiren parametric EQ status bytes must be 0 or 1.");
        }

        await QueryProtocol25Async(
            transaction => RazerHeadsetAudioProtocol.SetParametricEqStatus(
                transaction, profile, statuses),
            cancellationToken).ConfigureAwait(false);
        var (_, actual) = await ReadStatusCoreAsync(profile, cancellationToken).ConfigureAwait(false);
        if (!actual.SequenceEqual(statuses))
        {
            throw new InvalidOperationException("Seiren parametric EQ status readback mismatch.");
        }
    }

    private async Task<RazerParametricEqBand> ReadBandCoreAsync(
        byte profile,
        byte index,
        CancellationToken cancellationToken)
    {
        var actual = RazerHeadsetAudioProtocol.ReadParametricEqSetting(
            await QueryProtocol25Async(
                transaction => RazerHeadsetAudioProtocol.GetParametricEqSetting(
                    transaction, index, 0, profile),
                cancellationToken).ConfigureAwait(false));
        if (actual.Profile != profile || actual.Direction != 0 || actual.Index != index)
        {
            throw new InvalidDataException(
                $"Seiren parametric EQ returned profile {actual.Profile}, direction {actual.Direction}, band {actual.Index}; expected {profile}/0/{index}.");
        }

        try
        {
            RazerSeirenV3ProProtocol.ValidateBand(actual);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Seiren parametric EQ returned an invalid band {index}: {exception.Message}",
                exception);
        }

        return actual;
    }

    private async Task WriteBandCoreAsync(
        RazerParametricEqBand band,
        CancellationToken cancellationToken)
    {
        await QueryProtocol25Async(
            transaction => RazerHeadsetAudioProtocol.SetParametricEqSetting(transaction, band),
            cancellationToken).ConfigureAwait(false);
        var actual = await ReadBandCoreAsync(band.Profile, band.Index, cancellationToken)
            .ConfigureAwait(false);
        if (actual != band)
        {
            throw new InvalidOperationException(
                $"Seiren parametric EQ band {band.Index} readback mismatch.");
        }
    }

    private async Task WriteHighPassCoreAsync(
        bool enabled,
        byte value,
        CancellationToken cancellationToken)
    {
        var state = RazerSeirenV3ProProtocol.HighPassDeviceState(enabled, value);
        await QueryProtocol25Async(
            transaction => RazerHeadsetAudioProtocol.SetSeirenHighPassFilter(
                transaction, RazerSeirenV3ProProtocol.PresetProfile, state),
            cancellationToken).ConfigureAwait(false);
        var (_, actual) = RazerHeadsetAudioProtocol.ReadSeirenHighPassFilter(
            await QueryProtocol25Async(
                transaction => RazerHeadsetAudioProtocol.GetSeirenHighPassFilter(
                    transaction, RazerSeirenV3ProProtocol.PresetProfile),
                cancellationToken).ConfigureAwait(false));
        if (actual != state)
        {
            throw new InvalidOperationException(
                $"Seiren HPF readback was {actual}, expected {state}.");
        }
    }

    private async Task SetPresetCoreAsync(byte presetId, CancellationToken cancellationToken)
    {
        await QueryProtocol25Async(
            transaction => RazerHeadsetAudioProtocol.SetEqPreset(
                transaction, presetId, RazerSeirenV3ProProtocol.PresetProfile),
            cancellationToken).ConfigureAwait(false);
        var actual = RazerHeadsetAudioProtocol.ReadEqPreset(
            await QueryProtocol25Async(
                transaction => RazerHeadsetAudioProtocol.GetEqPreset(transaction),
                cancellationToken).ConfigureAwait(false));
        if (actual != presetId)
        {
            throw new InvalidOperationException(
                $"Seiren preset readback was {actual}, expected {presetId}.");
        }
    }

    private async Task<(bool Succeeded, string? Error)> RestoreSeirenStateCoreAsync(
        RazerSeirenParametricEqState previous)
    {
        var errors = new List<string>();
        async Task AttemptAsync(string label, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"restore Seiren parametric EQ {label} failed: {exception.Message}");
                errors.Add($"{label}: {exception.Message}");
            }
        }

        var profile = previous.ProfileId;
        await AttemptAsync(
            "preset",
            () => SetPresetCoreAsync(previous.PresetId, CancellationToken.None)).ConfigureAwait(false);
        await AttemptAsync(
            "status",
            () => WriteStatusCoreAsync(
                profile, previous.Statuses.ToArray(), CancellationToken.None)).ConfigureAwait(false);
        foreach (var band in previous.Bands)
        {
            await AttemptAsync(
                $"band {band.Index}",
                () => WriteBandCoreAsync(band, CancellationToken.None)).ConfigureAwait(false);
        }
        await AttemptAsync(
            "HPF",
            () => WriteHighPassCoreAsync(
                previous.HighPassEnabled, previous.HighPassValue, CancellationToken.None))
            .ConfigureAwait(false);
        await AttemptAsync(
            "verification",
            async () =>
            {
                var actual = await ReadSeirenCoreAsync(
                    previous.ProfileId,
                    CancellationToken.None).ConfigureAwait(false);
                if (actual.PresetId != previous.PresetId ||
                    actual.ProfileId != previous.ProfileId ||
                    !actual.Statuses.SequenceEqual(previous.Statuses) ||
                    !actual.Bands.SequenceEqual(previous.Bands) ||
                    actual.HighPassEnabled != previous.HighPassEnabled ||
                    (actual.HighPassEnabled &&
                     actual.HighPassValue != previous.HighPassValue))
                {
                    throw new InvalidOperationException(
                        "Seiren parametric EQ state did not match after restore.");
                }
            }).ConfigureAwait(false);

        return errors.Count == 0
            ? (true, null)
            : (false, string.Join("; ", errors));
    }

    private static void VerifyAppliedState(
        RazerSeirenParametricEqState actual,
        byte expectedPreset,
        IReadOnlyList<RazerParametricEqBand>? expectedBands,
        bool? expectedHpf,
        byte expectedHpfValue,
        IReadOnlyList<byte>? expectedStatuses = null)
    {
        if (actual.PresetId != expectedPreset)
        {
            throw new InvalidOperationException(
                $"Seiren preset readback was {actual.PresetId}, expected {expectedPreset}.");
        }

        if (expectedBands is not null)
        {
            if (!actual.Bands.SequenceEqual(expectedBands))
            {
                throw new InvalidOperationException("Seiren parametric EQ bands did not match after write.");
            }

            for (var index = 0; index < expectedBands.Count; index++)
            {
                if (actual.Statuses[index] != expectedBands[index].BandStatus)
                {
                    throw new InvalidOperationException(
                        $"Seiren parametric EQ band status {index} did not match after write.");
                }
            }
        }

        if (expectedHpf is { } enabled &&
            (actual.HighPassEnabled != enabled ||
             (enabled && actual.HighPassValue != expectedHpfValue)))
        {
            throw new InvalidOperationException("Seiren HPF did not match after write.");
        }

        if (expectedStatuses is not null &&
            !actual.Statuses.SequenceEqual(expectedStatuses))
        {
            throw new InvalidOperationException(
                "Seiren parametric EQ status table did not match after write.");
        }
    }

    private static void ValidateCustomBands(IReadOnlyList<RazerParametricEqBand> bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count != RazerSeirenV3ProProtocol.BandCount)
        {
            throw new ArgumentException("Custom Seiren EQ requires eight bands.", nameof(bands));
        }

        foreach (var band in bands)
        {
            if (band.Profile != RazerSeirenV3ProProtocol.CustomProfile)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bands), "Custom Seiren bands must use profile 6.");
            }
        }

        RazerSeirenV3ProProtocol.ValidateBands(bands);
    }

    private static RazerSeirenParametricEqWriteException CreateWriteException(
        Exception original,
        bool restored,
        string? recoveryError,
        RazerSeirenParametricEqState previous)
    {
        var recovery = restored
            ? "Previous Seiren parametric EQ state was restored."
            : $"Restoring the previous Seiren parametric EQ state failed: {recoveryError}";
        return new(
            $"Seiren parametric EQ write failed: {original.Message}. {recovery}",
            original,
            restored,
            recoveryError,
            previous);
    }

    private void RequireSeirenV3ProParameterEq()
    {
        if (!SupportsSeirenV3ProParametricEq)
        {
            throw new NotSupportedException(
                $"Razer product 0x{_productId:X4} has no Seiren V3 Pro parametric EQ control.");
        }
    }
}
