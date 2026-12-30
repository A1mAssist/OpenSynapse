using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerHapticsAccessoryService : IAsyncDisposable
{
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(10);
    private readonly RazerAccessoryCommandClient _client;

    internal RazerHapticsAccessoryService(RazerAccessoryCommandClient client) => _client = client;

    internal ushort ProductId => _client.ProductId;

    internal static async Task<RazerHapticsAccessoryService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        if (productId is not (0x0F45 or 0x0F6D))
        {
            return null;
        }

        var connection = await RazerAccessoryDiscovery.FindAsync(
            productId,
            91,
            diagnostic,
            cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerHapticsAccessoryService(
                new RazerAccessoryCommandClient(connection, diagnostic));
    }

    internal Task<RazerHapticsState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        ReadStateCoreAsync(includeRegions: true, cancellationToken);

    internal Task<RazerHapticsState> ReadGlobalStateAsync(CancellationToken cancellationToken = default) =>
        ReadStateCoreAsync(includeRegions: false, cancellationToken);

    private async Task<RazerHapticsState> ReadStateCoreAsync(
        bool includeRegions,
        CancellationToken cancellationToken)
    {
        var globalErrors = new List<string>();
        var mode = await TryReadAsync(
            "mode",
            RazerHapticsAccessoryProtocol.CreateGetMode(),
            RazerHapticsAccessoryProtocol.ReadMode,
            globalErrors,
            cancellationToken).ConfigureAwait(false);
        var (enabled, intensity) = await TryReadAsync(
            "intensity",
            RazerHapticsAccessoryProtocol.CreateGetIntensity(),
            RazerHapticsAccessoryProtocol.ReadIntensity,
            globalErrors,
            cancellationToken).ConfigureAwait(false);
        var gain = await TryReadScalarAsync(
            "gain",
            RazerHapticsAccessoryProtocol.GetGain,
            0,
            globalErrors,
            cancellationToken).ConfigureAwait(false);
        var perception = await TryReadScalarAsync(
            "perception",
            RazerHapticsAccessoryProtocol.GetPerception,
            0,
            globalErrors,
            cancellationToken).ConfigureAwait(false);
        var transient = await TryReadScalarAsync(
            "transient",
            RazerHapticsAccessoryProtocol.GetTransient,
            0,
            globalErrors,
            cancellationToken).ConfigureAwait(false);
        var signal = await TryReadScalarAsync(
            "signal",
            RazerHapticsAccessoryProtocol.GetSignalGain,
            0,
            globalErrors,
            cancellationToken).ConfigureAwait(false);

        List<RazerHapticsRegionState>? regions = includeRegions
            ? new(RazerHapticsAccessoryProtocol.RegionIds.Length)
            : null;
        var regionErrors = new List<string>();
        if (includeRegions)
        {
            foreach (var regionId in RazerHapticsAccessoryProtocol.RegionIds)
            {
                string? regionError = null;
                var percentage = 0;
                try
                {
                    var response = await QueryAsync(
                        RazerHapticsAccessoryProtocol.CreateGetRegionPerception(regionId),
                        cancellationToken).ConfigureAwait(false);
                    percentage = RazerHapticsAccessoryProtocol.ReadBigEndianScalar(response);
                    if (percentage is < 0 or > 100)
                    {
                        throw new InvalidDataException(
                            $"Sensa region {regionId} reported {percentage}%; expected 0..100.");
                    }
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    regionError = exception.Message;
                    regionErrors.Add($"region {regionId}: {exception.Message}");
                }

                regions!.Add(new RazerHapticsRegionState(
                    regionId,
                    percentage > 0,
                    percentage,
                    regionError));
            }
        }

        var errors = globalErrors.Concat(regionErrors).ToArray();
        return RazerHapticsAccessoryProtocol.ParseState(
            mode,
            enabled,
            intensity,
            gain,
            perception,
            transient,
            signal,
            errors.Length == 0 ? null : string.Join("; ", errors),
            regions,
            globalErrors.Count == 0 ? null : string.Join("; ", globalErrors));
    }

    internal async Task SetModeAsync(int mode, CancellationToken cancellationToken = default)
    {
        if (mode is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Sensa mode must be 0 or 1.");
        }

        var previous = await ReadModeRawAsync(cancellationToken).ConfigureAwait(false);
        if (previous == mode) return;
        await WriteWithRestoreAsync(
            "mode",
            (value, token) => WriteModeCoreAsync(value, token),
            previous,
            mode,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetIntensityAsync(
        bool enabled,
        int intensity,
        CancellationToken cancellationToken = default)
    {
        ValidateIntensity(intensity);
        var previous = await ReadIntensityRawAsync(cancellationToken).ConfigureAwait(false);
        if (previous == (enabled, intensity)) return;
        await WriteWithRestoreAsync(
            "intensity",
            (value, token) => WriteIntensityCoreAsync(value.Item1, value.Item2, token),
            previous,
            (enabled, intensity),
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetGainAsync(int value, CancellationToken cancellationToken = default)
    {
        ValidatePercentage(value, nameof(value));
        var previous = await ReadScalarRawAsync(
            RazerHapticsAccessoryProtocol.GetGain, 0, cancellationToken).ConfigureAwait(false);
        if (previous == value) return;
        await WriteWithRestoreAsync(
            "gain",
            (next, token) => WriteScalarCoreAsync(
                RazerHapticsAccessoryProtocol.GetGain,
                RazerHapticsAccessoryProtocol.SetGain,
                0,
                next,
                token),
            previous,
            value,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetPerceptionAsync(int value, CancellationToken cancellationToken = default)
    {
        ValidatePercentage(value, nameof(value));
        var previous = await ReadScalarRawAsync(
            RazerHapticsAccessoryProtocol.GetPerception, 0, cancellationToken).ConfigureAwait(false);
        if (previous == value) return;
        await WriteWithRestoreAsync(
            "perception",
            (next, token) => WriteScalarCoreAsync(
                RazerHapticsAccessoryProtocol.GetPerception,
                RazerHapticsAccessoryProtocol.SetPerception,
                0,
                next,
                token),
            previous,
            value,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetTransientAsync(int value, CancellationToken cancellationToken = default)
    {
        ValidatePercentage(value, nameof(value));
        var previous = await ReadScalarRawAsync(
            RazerHapticsAccessoryProtocol.GetTransient, 0, cancellationToken).ConfigureAwait(false);
        if (previous == value) return;
        await WriteWithRestoreAsync(
            "transient",
            (next, token) => WriteScalarCoreAsync(
                RazerHapticsAccessoryProtocol.GetTransient,
                RazerHapticsAccessoryProtocol.SetTransient,
                0,
                next,
                token),
            previous,
            value,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetSignalGainAsync(int value, CancellationToken cancellationToken = default)
    {
        ValidatePercentage(value, nameof(value));
        var previous = await ReadScalarRawAsync(
            RazerHapticsAccessoryProtocol.GetSignalGain, 0, cancellationToken).ConfigureAwait(false);
        if (previous == value) return;
        await WriteWithRestoreAsync(
            "signal gain",
            (next, token) => WriteScalarCoreAsync(
                RazerHapticsAccessoryProtocol.GetSignalGain,
                RazerHapticsAccessoryProtocol.SetSignalGain,
                0,
                next,
                token),
            previous,
            value,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetRegionAsync(
        int regionId,
        bool enabled,
        int percentage,
        CancellationToken cancellationToken = default)
    {
        RazerHapticsAccessoryProtocol.ValidateRegionId(regionId);
        ValidatePercentage(percentage, nameof(percentage));
        if (enabled && percentage == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percentage), "An enabled Sensa region needs at least 1%.");
        }

        var previous = await ReadRegionRawAsync(regionId, cancellationToken).ConfigureAwait(false);
        var desired = enabled ? percentage : 0;
        if (previous == desired) return;
        await WriteWithRestoreAsync(
            $"region {regionId}",
            (next, token) => WriteRegionCoreAsync(regionId, next, token),
            previous,
            desired,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies global and four-region settings as one transaction. Any failure or
    /// cancellation restores every field to the complete state read before the first write.
    /// </summary>
    internal async Task ApplyAsync(
        RazerHapticsDesiredState desired,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ValidateDesired(desired);
        var previous = await ReadStrictStateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyDesiredCoreAsync(desired, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception updateException) when (updateException is OperationCanceledException || IsExpected(updateException))
        {
            try
            {
                using var timeout = new CancellationTokenSource(RestoreTimeout);
                await ApplyDesiredCoreAsync(ToDesired(previous), timeout.Token).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Sensa haptics update failed and the previous state could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    /// <summary>
    /// Applies only the six global controls as a transaction. Regions are neither
    /// read nor written, so a firmware that cannot answer the documented regional
    /// Perception queries still retains its global controls.
    /// </summary>
    internal async Task ApplyGlobalAsync(
        RazerHapticsGlobalState desired,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ValidateGlobalDesired(desired);
        var previous = await ReadStrictGlobalStateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyGlobalCoreAsync(desired, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception updateException) when (updateException is OperationCanceledException || IsExpected(updateException))
        {
            try
            {
                using var timeout = new CancellationTokenSource(RestoreTimeout);
                await ApplyGlobalCoreAsync(previous, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Sensa haptics global update failed and the previous state could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    /// <summary>
    /// Sends one documented Interhaptics preview frame (class 0x16, command 0x0E).
    /// The middleware sends this without reading a response; the firmware plays the
    /// embedded waveform and ends it by itself. Cancelling releases the pending write.
    /// </summary>
    internal async Task PreviewRegionAsync(
        int regionId,
        CancellationToken cancellationToken = default)
    {
        var frame = RazerHapticsAccessoryProtocol.CreatePreviewFrame(regionId);
        var request = _client.CreateRequest(
            RazerHapticsAccessoryProtocol.CommandClass,
            RazerHapticsAccessoryProtocol.PreviewCommand,
            frame,
            checked((byte)frame.Length));
        await _client.SendRawAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyDesiredCoreAsync(
        RazerHapticsDesiredState desired,
        CancellationToken cancellationToken)
    {
        await ApplyGlobalCoreAsync(
            new RazerHapticsGlobalState(
                desired.Mode,
                desired.IntensityEnabled,
                desired.Intensity,
                desired.Gain,
                desired.Perception,
                desired.Transient,
                desired.SignalGain),
            cancellationToken).ConfigureAwait(false);
        foreach (var region in desired.Regions)
        {
            await WriteRegionCoreAsync(
                region.RegionId,
                region.Enabled ? region.Percentage : 0,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyGlobalCoreAsync(
        RazerHapticsGlobalState desired,
        CancellationToken cancellationToken)
    {
        await WriteModeCoreAsync(desired.Mode, cancellationToken).ConfigureAwait(false);
        await WriteIntensityCoreAsync(
            desired.IntensityEnabled, desired.Intensity, cancellationToken).ConfigureAwait(false);
        await WriteScalarCoreAsync(
            RazerHapticsAccessoryProtocol.GetGain,
            RazerHapticsAccessoryProtocol.SetGain,
            0,
            desired.Gain,
            cancellationToken).ConfigureAwait(false);
        await WriteScalarCoreAsync(
            RazerHapticsAccessoryProtocol.GetPerception,
            RazerHapticsAccessoryProtocol.SetPerception,
            0,
            desired.Perception,
            cancellationToken).ConfigureAwait(false);
        await WriteScalarCoreAsync(
            RazerHapticsAccessoryProtocol.GetTransient,
            RazerHapticsAccessoryProtocol.SetTransient,
            0,
            desired.Transient,
            cancellationToken).ConfigureAwait(false);
        await WriteScalarCoreAsync(
            RazerHapticsAccessoryProtocol.GetSignalGain,
            RazerHapticsAccessoryProtocol.SetSignalGain,
            0,
            desired.SignalGain,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<RazerHapticsState> ReadStrictStateAsync(CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (state.Error is not null || state.Regions is not { Count: 4 })
        {
            throw new InvalidOperationException(
                "Cannot change Sensa haptics without a complete readable state: " +
                (state.Error ?? "region table is missing."));
        }

        return state;
    }

    private async Task<RazerHapticsGlobalState> ReadStrictGlobalStateAsync(
        CancellationToken cancellationToken)
    {
        var state = await ReadGlobalStateAsync(cancellationToken).ConfigureAwait(false);
        if (state.GlobalError is not null)
        {
            throw new InvalidOperationException(
                "Cannot change Sensa global haptics without a complete readable state: " +
                state.GlobalError);
        }

        return new RazerHapticsGlobalState(
            state.Mode,
            state.IntensityEnabled,
            state.Intensity,
            state.Gain,
            state.Perception,
            state.Transient,
            state.SignalGain);
    }

    private static void ValidateDesired(RazerHapticsDesiredState desired)
    {
        ValidateGlobalDesired(new RazerHapticsGlobalState(
            desired.Mode,
            desired.IntensityEnabled,
            desired.Intensity,
            desired.Gain,
            desired.Perception,
            desired.Transient,
            desired.SignalGain));
        if (desired.Regions is null || desired.Regions.Count != 4 ||
            desired.Regions.Select(item => item.RegionId).Distinct().Count() != 4)
        {
            throw new ArgumentException(
                "Sensa desired state must contain all four region ids exactly once.",
                nameof(desired));
        }

        foreach (var region in desired.Regions)
        {
            RazerHapticsAccessoryProtocol.ValidateRegionId(region.RegionId);
            ValidatePercentage(region.Percentage, nameof(region.Percentage));
            if (region.Enabled && region.Percentage == 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(desired), "An enabled Sensa region needs at least 1%.");
            }
        }
    }

    private static void ValidateGlobalDesired(RazerHapticsGlobalState desired)
    {
        if (desired.Mode is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(desired), "Sensa mode must be 0 or 1.");
        }

        ValidateIntensity(desired.Intensity);
        ValidatePercentage(desired.Gain, nameof(desired.Gain));
        ValidatePercentage(desired.Perception, nameof(desired.Perception));
        ValidatePercentage(desired.Transient, nameof(desired.Transient));
        ValidatePercentage(desired.SignalGain, nameof(desired.SignalGain));
    }

    private static RazerHapticsDesiredState ToDesired(RazerHapticsState state)
    {
        if (state.Regions is not { Count: 4 })
        {
            throw new InvalidOperationException("Sensa state does not contain four regions.");
        }

        return new RazerHapticsDesiredState(
            state.Mode,
            state.IntensityEnabled,
            state.Intensity,
            state.Gain,
            state.Perception,
            state.Transient,
            state.SignalGain,
            state.Regions.Select(item =>
                new RazerHapticsRegionSetting(
                    item.RegionId,
                    item.Enabled,
                    item.Percentage)).ToArray());
    }

    private async Task WriteWithRestoreAsync<T>(
        string label,
        Func<T, CancellationToken, Task> write,
        T previous,
        T desired,
        CancellationToken cancellationToken)
    {
        try
        {
            await write(desired, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception updateException) when (updateException is OperationCanceledException || IsExpected(updateException))
        {
            try
            {
                using var timeout = new CancellationTokenSource(RestoreTimeout);
                await write(previous, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    $"Sensa {label} update failed and the previous value could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    private async Task<int> ReadModeRawAsync(CancellationToken cancellationToken)
    {
        var response = await QueryAsync(
            RazerHapticsAccessoryProtocol.CreateGetMode(), cancellationToken).ConfigureAwait(false);
        return RazerHapticsAccessoryProtocol.ReadMode(response);
    }

    private async Task<(bool Enabled, int Value)> ReadIntensityRawAsync(CancellationToken cancellationToken)
    {
        var response = await QueryAsync(
            RazerHapticsAccessoryProtocol.CreateGetIntensity(), cancellationToken).ConfigureAwait(false);
        return RazerHapticsAccessoryProtocol.ReadIntensity(response);
    }

    private async Task<int> ReadScalarRawAsync(
        byte getCommand,
        int regionId,
        CancellationToken cancellationToken)
    {
        var request = regionId == 0
            ? RazerHapticsAccessoryProtocol.CreateGetScalar(getCommand)
            : RazerHapticsAccessoryProtocol.CreateGetRegionPerception(regionId);
        var response = await QueryAsync(request, cancellationToken).ConfigureAwait(false);
        return RazerHapticsAccessoryProtocol.ReadBigEndianScalar(response);
    }

    private Task<int> ReadRegionRawAsync(int regionId, CancellationToken cancellationToken) =>
        ReadScalarRawAsync(RazerHapticsAccessoryProtocol.GetPerception, regionId, cancellationToken);

    private async Task WriteModeCoreAsync(int mode, CancellationToken cancellationToken)
    {
        await QueryAsync(
            RazerHapticsAccessoryProtocol.CreateSetMode(mode), cancellationToken).ConfigureAwait(false);
        var actual = await ReadModeRawAsync(cancellationToken).ConfigureAwait(false);
        if (actual != mode)
        {
            throw new InvalidOperationException(
                $"Sensa mode readback was {actual}; expected {mode}.");
        }
    }

    private async Task WriteIntensityCoreAsync(
        bool enabled,
        int intensity,
        CancellationToken cancellationToken)
    {
        await QueryAsync(
            RazerHapticsAccessoryProtocol.CreateSetIntensity(enabled, intensity),
            cancellationToken).ConfigureAwait(false);
        var actual = await ReadIntensityRawAsync(cancellationToken).ConfigureAwait(false);
        if (actual != (enabled, intensity))
        {
            throw new InvalidOperationException(
                $"Sensa intensity readback was enabled={actual.Enabled}, value={actual.Value}; " +
                $"expected enabled={enabled}, value={intensity}.");
        }
    }

    private async Task WriteScalarCoreAsync(
        byte getCommand,
        byte setCommand,
        int regionId,
        int value,
        CancellationToken cancellationToken)
    {
        var request = regionId == 0
            ? RazerHapticsAccessoryProtocol.CreateSetScalar(setCommand, value)
            : RazerHapticsAccessoryProtocol.CreateSetRegionPerception(regionId, value);
        await QueryAsync(request, cancellationToken).ConfigureAwait(false);
        var actual = await ReadScalarRawAsync(getCommand, regionId, cancellationToken).ConfigureAwait(false);
        if (actual != value)
        {
            throw new InvalidOperationException(
                $"Sensa scalar readback was {actual}; expected {value}.");
        }
    }

    private Task WriteRegionCoreAsync(int regionId, int percentage, CancellationToken cancellationToken) =>
        WriteScalarCoreAsync(
            RazerHapticsAccessoryProtocol.GetPerception,
            RazerHapticsAccessoryProtocol.SetPerception,
            regionId,
            percentage,
            cancellationToken);

    private Task<byte[]> QueryAsync(byte[] request, CancellationToken cancellationToken) =>
        _client.QueryAsync(
            request[RazerFeatureReport.DataSizeOffset],
            request[RazerFeatureReport.CommandClassOffset],
            request[RazerFeatureReport.CommandIdOffset],
            request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, request[RazerFeatureReport.DataSizeOffset]),
            cancellationToken);

    private async Task<T> TryReadAsync<T>(
        string label,
        byte[] request,
        Func<byte[], T> parse,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await QueryAsync(request, cancellationToken).ConfigureAwait(false);
            return parse(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return default!;
        }
    }

    private async Task<int> TryReadScalarAsync(
        string label,
        byte getCommand,
        int regionId,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        var request = regionId == 0
            ? RazerHapticsAccessoryProtocol.CreateGetScalar(getCommand)
            : RazerHapticsAccessoryProtocol.CreateGetRegionPerception(regionId);
        return await TryReadAsync(
            label,
            request,
            response => RazerHapticsAccessoryProtocol.ReadBigEndianScalar(response),
            errors,
            cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateIntensity(int intensity)
    {
        if (intensity is < 1 or > 6)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intensity), intensity, "Sensa haptics intensity must be 1..6.");
        }
    }

    private static void ValidatePercentage(int percentage, string parameterName)
    {
        if (percentage is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                parameterName, percentage, "Sensa haptics percentage must be 0..100.");
        }
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
