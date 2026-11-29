using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerAwBleHeadsetService
{
    public Task<IReadOnlyList<sbyte>> ReadMicCustomEqBandsAsync(
        CancellationToken cancellationToken = default) =>
        ReadMicCustomEqBandsCoreAsync(ProbeTimeout, cancellationToken);

    public async Task<IReadOnlyList<sbyte>> SetMicCustomEqAsync(
        IReadOnlyList<sbyte> levels,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        _ = RazerAwBleProtocol.CreateMicEqBandsRequest(levels);
        if (!enabled)
        {
            var current = await ReadMicCustomEqBandsAsync(cancellationToken).ConfigureAwait(false);
            await SetMicEqPresetAsync(RazerAwBleProtocol.DefaultEqPreset, cancellationToken)
                .ConfigureAwait(false);
            return current;
        }

        return await SetEqualizerAsync(RazerAwBleProtocol.CustomEqPreset, levels, true, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<sbyte>> SetMicCustomEqBandsAsync(
        IReadOnlyList<sbyte> levels,
        CancellationToken cancellationToken = default)
    {
        var request = RazerAwBleProtocol.CreateMicEqBandsRequest(levels);

        var previous = await ReadMicCustomEqBandsCoreAsync(_timeout, cancellationToken)
            .ConfigureAwait(false);
        if (previous.SequenceEqual(levels))
        {
            return previous;
        }

        try
        {
            var acknowledgement = await _transport.ExchangeAsync(
                request,
                _timeout,
                cancellationToken).ConfigureAwait(false);
            if (acknowledgement is null)
            {
                throw new InvalidOperationException(
                    "The headset did not acknowledge the custom mic EQ write.");
            }

            if (!RazerAwBleProtocol.TryParseWriteAck(
                    acknowledgement, RazerAwBleProtocol.MicCustomEqBandsSetCommand, out var status) || status != 0)
            {
                throw new InvalidDataException(
                    "The headset rejected the custom mic EQ write or returned an invalid acknowledgement.");
            }

            var actual = await ReadMicCustomEqBandsCoreAsync(_timeout, cancellationToken)
                .ConfigureAwait(false);
            if (!actual.SequenceEqual(levels))
            {
                throw new InvalidOperationException(
                    "Custom mic EQ readback did not match the requested values.");
            }

            return actual;
        }
        catch
        {
            await TryRestoreMicEqBandsAsync(previous).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// The bundle switches the speaker to the custom preset (255) before writing
    /// the ten custom bands; disabling it switches back to the default preset.
    /// </summary>
    public async Task<IReadOnlyList<sbyte>> SetCustomEqAsync(
        IReadOnlyList<sbyte> levels,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        _ = RazerAwBleProtocol.CreateEqBandsRequest(levels);
        if (!enabled)
        {
            var current = await ReadCustomEqBandsAsync(cancellationToken).ConfigureAwait(false);
            await SetEqPresetAsync(RazerAwBleProtocol.DefaultEqPreset, cancellationToken)
                .ConfigureAwait(false);
            return current;
        }

        return await SetEqualizerAsync(RazerAwBleProtocol.CustomEqPreset, levels, false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Applies a preset and its saved custom bank together, restoring both on failure.</summary>
    public async Task<IReadOnlyList<sbyte>> SetEqualizerAsync(
        byte preset,
        IReadOnlyList<sbyte> levels,
        bool microphone,
        CancellationToken cancellationToken = default)
    {
        if (!(microphone ? RazerAwBleProtocol.IsKnownMicEqPreset(preset) : RazerAwBleProtocol.IsKnownEqPreset(preset)))
            throw new ArgumentOutOfRangeException(nameof(preset));
        _ = microphone ? RazerAwBleProtocol.CreateMicEqBandsRequest(levels) : RazerAwBleProtocol.CreateEqBandsRequest(levels);
        var desired = levels.ToArray();
        var previousPreset = await ReadPreset(cancellationToken).ConfigureAwait(false);
        var previousBands = await (microphone ? ReadMicCustomEqBandsAsync(cancellationToken) : ReadCustomEqBandsAsync(cancellationToken))
            .ConfigureAwait(false);
        try
        {
            if (!previousBands.SequenceEqual(desired))
            {
                await SetPreset(RazerAwBleProtocol.CustomEqPreset, cancellationToken).ConfigureAwait(false);
                await SetBands(desired, cancellationToken).ConfigureAwait(false);
            }
            await SetPreset(preset, cancellationToken).ConfigureAwait(false);
            return desired;
        }
        catch
        {
            try
            {
                try
                {
                    await SetPreset(RazerAwBleProtocol.CustomEqPreset, CancellationToken.None).ConfigureAwait(false);
                    await SetBands(previousBands, CancellationToken.None).ConfigureAwait(false);
                }
                finally { await SetPreset(previousPreset, CancellationToken.None).ConfigureAwait(false); }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"aw ble restore {(microphone ? "mic " : "")}EQ failed: {exception.Message}");
            }
            throw;
        }

        Task<byte> ReadPreset(CancellationToken token) => microphone ? ReadMicEqPresetAsync(token) : ReadEqPresetAsync(token);
        Task<byte> SetPreset(byte value, CancellationToken token) => microphone ? SetMicEqPresetAsync(value, token) : SetEqPresetAsync(value, token);
        Task<IReadOnlyList<sbyte>> SetBands(IReadOnlyList<sbyte> value, CancellationToken token) =>
            microphone ? SetMicCustomEqBandsAsync(value, token) : SetCustomEqBandsAsync(value, token);
    }

    private async Task<IReadOnlyList<sbyte>> ReadMicCustomEqBandsCoreAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var response = await ReadFrameAsync(
            RazerAwBleProtocol.MicCustomEqBandsGetCommand,
            "custom mic EQ bands",
            cancellationToken,
            timeout).ConfigureAwait(false);
        if (!RazerAwBleProtocol.TryParseMicEqBands(response, out var levels))
        {
            throw new InvalidDataException(
                "The headset returned an invalid custom mic EQ reply.");
        }

        return levels;
    }

    private async Task TryRestoreMicEqBandsAsync(IReadOnlyList<sbyte> levels)
    {
        try
        {
            var acknowledgement = await _transport.ExchangeAsync(
                RazerAwBleProtocol.CreateMicEqBandsRequest(levels),
                _timeout,
                CancellationToken.None).ConfigureAwait(false);
            if (acknowledgement is null)
            {
                _diagnostic?.Invoke("aw ble restore custom mic EQ bands: no acknowledgement");
            }
            else if (!RazerAwBleProtocol.IsReplyForCommand(
                         acknowledgement,
                         RazerAwBleProtocol.MicCustomEqBandsSetCommand))
            {
                _diagnostic?.Invoke("aw ble restore custom mic EQ bands: invalid acknowledgement");
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"aw ble restore custom mic EQ bands failed: {exception.Message}");
        }
    }

}
