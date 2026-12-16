using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerMixer053ERoutingState(
    bool Available,
    IReadOnlyList<bool>? Values,
    string? Error);

public sealed record RazerMixer053EMicEqState(
    bool Available,
    bool? Enabled,
    IReadOnlyList<int>? Bands,
    string? Error);

public sealed partial class RazerMixer053EService
{
    private sealed record MicEqSnapshot(bool Enabled, int[] Bands);

    /// <summary>
    /// True when the optional Razer native DLL was loaded. This only means the
    /// provider is present; HID remains the default path until a native probe is
    /// requested.
    /// </summary>
    public bool NativeAvailable => _native?.IsAvailable == true;

    /// <summary>
    /// Read-only native probe: enumerate render/capture devices and read the raw
    /// peak property. Returns null when the DLL is absent or initialization fails.
    /// </summary>
    public async Task<RazerMixer053ENativeProbe?> ProbeNativeAsync(
        CancellationToken cancellationToken = default)
    {
        if (_native is null ||
            !await _native.InitializeAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var capture = _native.EnumerateDevices(1);
        var render = _native.EnumerateDevices(0);
        var peaks = new List<RazerMixer053ENativeDevicePeak>();
        foreach (var device in capture.Concat(render))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_native.ReadPeak(device) is { } peak)
            {
                peaks.Add(new RazerMixer053ENativeDevicePeak(device, peak));
            }
        }

        return new RazerMixer053ENativeProbe(capture, render, peaks);
    }

    /// <summary>
    /// Reads all 32 input x output routes through RazerT2MixerSettingControl.
    /// The native DLL is authoritative; when it is unavailable or any pair
    /// cannot be read the matrix is unavailable instead of being synthesized.
    /// </summary>
    public async Task<RazerMixer053ERoutingState> ReadRoutingAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
            var values = new bool[
                RazerMixer053EProtocol.RouteInputCount *
                RazerMixer053EProtocol.RouteOutputCount];
            var index = 0;
            for (var input = 0; input < RazerMixer053EProtocol.RouteInputCount; input++)
            {
                for (var output = 0; output < RazerMixer053EProtocol.RouteOutputCount; output++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var enabled = native.ReadRoute(input, output);
                    if (enabled is null)
                    {
                        return new RazerMixer053ERoutingState(
                            false,
                            null,
                            $"053E routing {input}->{output} could not be read.");
                    }

                    values[index++] = enabled.Value;
                }
            }

            return new RazerMixer053ERoutingState(true, values, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Diagnose("routing read", exception);
            return new RazerMixer053ERoutingState(false, null, exception.Message);
        }
    }

    /// <summary>
    /// Changes exactly one input -> output route. The previous value is restored
    /// when the native readback does not match the requested state.
    /// </summary>
    public async Task SetRouteAsync(
        int input,
        int output,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (input is < 0 or >= RazerMixer053EProtocol.RouteInputCount)
        {
            throw new ArgumentOutOfRangeException(nameof(input), "053E routing input must be 0..7.");
        }

        if (output is < 0 or >= RazerMixer053EProtocol.RouteOutputCount)
        {
            throw new ArgumentOutOfRangeException(nameof(output), "053E routing output must be 0..3.");
        }

        var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
        var previous = native.ReadRoute(input, output)
            ?? throw new InvalidDataException($"053E route {input}->{output} could not be read.");
        if (previous == enabled)
        {
            return;
        }

        try
        {
            if (!native.SetRoute(input, output, enabled))
            {
                throw new InvalidOperationException($"053E route {input}->{output} write was rejected.");
            }

            if (await WaitForRouteAsync(native, input, output, enabled, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            throw new InvalidOperationException($"053E route {input}->{output} readback did not match.");
        }
        catch
        {
            await TryRestoreRouteAsync(native, input, output, previous).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Applies a complete 8 x 4 routing snapshot, writing only changed cells.
    /// If a write or readback fails, every touched cell is restored before the
    /// exception escapes.
    /// </summary>
    public async Task SetRoutingAsync(
        IReadOnlyList<bool> desired,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        if (desired.Count != RazerMixer053EProtocol.RouteInputCount * RazerMixer053EProtocol.RouteOutputCount)
        {
            throw new ArgumentException("053E routing must contain exactly 32 input/output cells.", nameof(desired));
        }

        var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
        var current = new bool[desired.Count];
        var index = 0;
        for (var input = 0; input < RazerMixer053EProtocol.RouteInputCount; input++)
        {
            for (var output = 0; output < RazerMixer053EProtocol.RouteOutputCount; output++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current[index] = native.ReadRoute(input, output)
                    ?? throw new InvalidDataException($"053E route {input}->{output} could not be read.");
                index++;
            }
        }

        var attempted = new List<(int Input, int Output, bool Previous)>();
        try
        {
            for (var cell = 0; cell < desired.Count; cell++)
            {
                if (desired[cell] == current[cell])
                {
                    continue;
                }

                var input = cell / RazerMixer053EProtocol.RouteOutputCount;
                var output = cell % RazerMixer053EProtocol.RouteOutputCount;
                attempted.Add((input, output, current[cell]));
                if (!native.SetRoute(input, output, desired[cell]))
                {
                    throw new InvalidOperationException($"053E route {input}->{output} write was rejected.");
                }

                if (!await WaitForRouteAsync(native, input, output, desired[cell], cancellationToken)
                        .ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        $"053E route {input}->{output} readback did not match.");
                }
            }
        }
        catch
        {
            for (var restoreIndex = attempted.Count - 1; restoreIndex >= 0; restoreIndex--)
            {
                var cell = attempted[restoreIndex];
                await TryRestoreRouteAsync(native, cell.Input, cell.Output, cell.Previous)
                    .ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Reads the native microphone EQ enable flag and all ten bands.</summary>
    public async Task<RazerMixer053EMicEqState> ReadMicEqAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
            var snapshot = await ReadMicEqCoreAsync(native, cancellationToken).ConfigureAwait(false);
            return new RazerMixer053EMicEqState(true, snapshot.Enabled, snapshot.Bands, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Diagnose("microphone EQ read", exception);
            return new RazerMixer053EMicEqState(false, null, null, exception.Message);
        }
    }

    public Task SetMicEqEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SetMicEqAsync(enabled, bands: null, cancellationToken);

    public Task SetMicEqBandAsync(
        int bandIndex,
        int level,
        CancellationToken cancellationToken = default)
    {
        if (bandIndex is < 0 or >= RazerMixer053EProtocol.MicEqBandCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bandIndex), "053E microphone EQ band must be 0..9.");
        }

        if (level is < RazerMixer053EProtocol.MicEqMinLevel or
            > RazerMixer053EProtocol.MicEqMaxLevel)
        {
            throw new ArgumentOutOfRangeException(
                nameof(level),
                "053E microphone EQ level must be between -12 and 12 dB.");
        }

        return SetMicEqBandCoreAsync(bandIndex, level, cancellationToken);
    }

    /// <summary>
    /// Writes microphone EQ enable and/or any changed bands through the bundle's
    /// 66-byte HID output frames, then verifies each change through the native
    /// readback. Every attempted change is rolled back on failure.
    /// </summary>
    public async Task SetMicEqAsync(
        bool? enabled,
        IReadOnlyList<int>? bands,
        CancellationToken cancellationToken = default)
    {
        if (bands is not null)
        {
            if (bands.Count != RazerMixer053EProtocol.MicEqBandCount)
            {
                throw new ArgumentException(
                    "053E microphone EQ must contain exactly ten bands.",
                    nameof(bands));
            }

            for (var index = 0; index < bands.Count; index++)
            {
                if (bands[index] is < RazerMixer053EProtocol.MicEqMinLevel or
                    > RazerMixer053EProtocol.MicEqMaxLevel)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(bands),
                        $"053E microphone EQ band {index} must be between -12 and 12 dB.");
                }
            }
        }

        if (enabled is null && bands is null)
        {
            return;
        }

        var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
        var current = await ReadMicEqCoreAsync(native, cancellationToken).ConfigureAwait(false);
        var desiredEnabled = enabled ?? current.Enabled;
        var desiredBands = bands?.ToArray() ?? current.Bands;
        if (desiredEnabled == current.Enabled && desiredBands.SequenceEqual(current.Bands))
        {
            return;
        }

        await ApplyMicEqCoreAsync(
            native,
            current,
            desiredEnabled,
            desiredBands,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task SetMicEqBandCoreAsync(
        int bandIndex,
        int level,
        CancellationToken cancellationToken)
    {
        var native = await GetNativeControlAsync(cancellationToken).ConfigureAwait(false);
        var current = await ReadMicEqCoreAsync(native, cancellationToken).ConfigureAwait(false);
        var desiredBands = current.Bands.ToArray();
        desiredBands[bandIndex] = level;
        if (desiredBands[bandIndex] == current.Bands[bandIndex])
        {
            return;
        }

        await ApplyMicEqCoreAsync(
            native,
            current,
            current.Enabled,
            desiredBands,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyMicEqCoreAsync(
        IRazerMixer053ENative native,
        MicEqSnapshot current,
        bool desiredEnabled,
        IReadOnlyList<int> desiredBands,
        CancellationToken cancellationToken)
    {
        var attemptedEnable = false;
        var attemptedBands = new List<int>();
        try
        {
            if (desiredEnabled != current.Enabled)
            {
                attemptedEnable = true;
                await SendOutputAsync(
                    RazerMixer053EProtocol.CreateSetMicEqEnabled(desiredEnabled),
                    cancellationToken).ConfigureAwait(false);
                if (!await WaitForMicEqEnabledAsync(native, desiredEnabled, cancellationToken)
                        .ConfigureAwait(false))
                {
                    throw new InvalidOperationException("053E microphone EQ enable readback did not match.");
                }
            }

            for (var index = 0; index < RazerMixer053EProtocol.MicEqBandCount; index++)
            {
                var desired = desiredBands[index];
                if (desired == current.Bands[index])
                {
                    continue;
                }

                attemptedBands.Add(index);
                await SendOutputAsync(
                    RazerMixer053EProtocol.CreateSetMicEqBand(index, desired),
                    cancellationToken).ConfigureAwait(false);
                if (!await WaitForMicEqBandAsync(native, index, desired, cancellationToken)
                        .ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        $"053E microphone EQ band {index} readback did not match.");
                }
            }
        }
        catch
        {
            await TryRestoreMicEqAsync(native, current, attemptedEnable, attemptedBands)
                .ConfigureAwait(false);
            throw;
        }
    }

    private async Task<MicEqSnapshot> ReadMicEqCoreAsync(
        IRazerMixer053ENative native,
        CancellationToken cancellationToken)
    {
        var enabled = native.ReadMicEqEnabled()
            ?? throw new InvalidDataException("053E microphone EQ enable could not be read.");
        var bands = new int[RazerMixer053EProtocol.MicEqBandCount];
        for (var index = 0; index < bands.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bands[index] = native.ReadMicEqBand(index)
                ?? throw new InvalidDataException(
                    $"053E microphone EQ band {index} could not be read.");
        }

        return new MicEqSnapshot(enabled, bands);
    }

    private async Task<IRazerMixer053ENative> GetNativeControlAsync(CancellationToken cancellationToken)
    {
        if (_native is null)
        {
            throw new NotSupportedException("053E native mixer control is unavailable.");
        }

        if (!await _native.InitializeAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new NotSupportedException("053E native mixer control could not be initialized.");
        }

        return _native;
    }

    private async Task<bool> WaitForRouteAsync(
        IRazerMixer053ENative native,
        int input,
        int output,
        bool expected,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < ReadbackAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (native.ReadRoute(input, output) == expected)
            {
                return true;
            }

            if (attempt + 1 < ReadbackAttempts)
            {
                await Task.Delay(ReadbackDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private async Task<bool> WaitForMicEqEnabledAsync(
        IRazerMixer053ENative native,
        bool expected,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < ReadbackAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (native.ReadMicEqEnabled() == expected)
            {
                return true;
            }

            if (attempt + 1 < ReadbackAttempts)
            {
                await Task.Delay(ReadbackDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private async Task<bool> WaitForMicEqBandAsync(
        IRazerMixer053ENative native,
        int bandIndex,
        int expected,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < ReadbackAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (native.ReadMicEqBand(bandIndex) == expected)
            {
                return true;
            }

            if (attempt + 1 < ReadbackAttempts)
            {
                await Task.Delay(ReadbackDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private async Task TryRestoreRouteAsync(
        IRazerMixer053ENative native,
        int input,
        int output,
        bool previous)
    {
        try
        {
            if (!native.SetRoute(input, output, previous))
            {
                Diagnose("restore routing", new InvalidOperationException("Native route restore was rejected."));
                return;
            }

            if (!await WaitForRouteAsync(native, input, output, previous, CancellationToken.None)
                    .ConfigureAwait(false))
            {
                Diagnose(
                    "restore routing",
                    new InvalidOperationException(
                        $"053E route {input}->{output} restore readback did not match."));
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Diagnose("restore routing", exception);
        }
    }

    private async Task TryRestoreMicEqAsync(
        IRazerMixer053ENative native,
        MicEqSnapshot previous,
        bool restoreEnabled,
        IReadOnlyList<int> attemptedBands)
    {
        foreach (var bandIndex in attemptedBands)
        {
            try
            {
                await SendOutputAsync(
                    RazerMixer053EProtocol.CreateSetMicEqBand(bandIndex, previous.Bands[bandIndex]),
                    CancellationToken.None).ConfigureAwait(false);
                if (!await WaitForMicEqBandAsync(
                        native,
                        bandIndex,
                        previous.Bands[bandIndex],
                        CancellationToken.None).ConfigureAwait(false))
                {
                    Diagnose(
                        $"restore microphone EQ band {bandIndex}",
                        new InvalidOperationException("Restored value did not read back."));
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                Diagnose($"restore microphone EQ band {bandIndex}", exception);
            }
        }

        if (restoreEnabled)
        {
            try
            {
                await SendOutputAsync(
                    RazerMixer053EProtocol.CreateSetMicEqEnabled(previous.Enabled),
                    CancellationToken.None).ConfigureAwait(false);
                if (!await WaitForMicEqEnabledAsync(native, previous.Enabled, CancellationToken.None)
                        .ConfigureAwait(false))
                {
                    Diagnose(
                        "restore microphone EQ enable",
                        new InvalidOperationException("Restored value did not read back."));
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                Diagnose("restore microphone EQ enable", exception);
            }
        }
    }
}
