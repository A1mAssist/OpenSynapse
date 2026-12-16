using System.ComponentModel;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.Windows.Protocols.BlackSharkV3ProProtocol;

namespace OpenSynapse.Windows.Devices;

public sealed partial class BlackSharkHeadsetService
{
    internal async Task<(byte Preset, int[] Levels)> ReadMicEqualizerAsync(CancellationToken token)
    {
        if (!SupportsMicEq(_connection.ProductId))
        {
            throw new NotSupportedException("This BlackShark model does not expose microphone EQ.");
        }

        await SpeakerEqGate.WaitAsync(token).ConfigureAwait(false);
        try { return await ReadMicEqualizerCoreAsync(token).ConfigureAwait(false); }
        finally { SpeakerEqGate.Release(); }
    }

    private async Task<(byte Preset, int[] Levels)> ReadMicEqualizerCoreAsync(CancellationToken token)
    {
        var presetResponse = await ReadResponseAsync(
            CreateGetMicEqPreset(_connection.Wireless), token).ConfigureAwait(false)
            ?? throw new IOException("BlackShark microphone EQ preset did not return a response.");
        if (presetResponse.CommandClass != GetMicEqPreset)
        {
            throw new InvalidDataException("BlackShark microphone EQ preset response has an unexpected class.");
        }
        var preset = ReadMicEqPreset(presetResponse.Arguments);

        var bandsResponse = await ReadResponseAsync(
            CreateGetMicEqBands(_connection.Wireless), token).ConfigureAwait(false)
            ?? throw new IOException("BlackShark microphone EQ bands did not return a response.");
        if (bandsResponse.CommandClass != GetMicEqBands)
        {
            throw new InvalidDataException("BlackShark microphone EQ band response has an unexpected class.");
        }
        var levels = ReadMicEqBands(bandsResponse.Arguments);
        return (preset, levels);
    }

    internal async Task<(byte Preset, int[] Levels)> SetMicEqualizerAsync(
        BlackSharkMicEqualizerSettings settings,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (!SupportsMicEq(_connection.ProductId))
        {
            throw new NotSupportedException("This BlackShark model does not expose microphone EQ.");
        }

        await SpeakerEqGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var before = await ReadMicEqualizerCoreAsync(token).ConfigureAwait(false);
            var presetChanged = before.Preset != settings.Preset;
            var bandsChanged = settings.Preset == MicPresetCustom &&
                !before.Levels.SequenceEqual(settings.Levels);
            if (!presetChanged && !bandsChanged)
            {
                return before;
            }

            var touchedPreset = false;
            var touchedBands = false;
            try
            {
                if (presetChanged)
                {
                    touchedPreset = true;
                    await WriteAndVerifyMicPresetAsync(settings.Preset, token).ConfigureAwait(false);
                }

                if (bandsChanged)
                {
                    touchedBands = true;
                    await WriteAndVerifyMicBandsAsync(settings.Levels, token).ConfigureAwait(false);
                }

                var actual = await ReadMicEqualizerCoreAsync(token).ConfigureAwait(false);
                if (actual.Preset != settings.Preset ||
                    (settings.Preset == MicPresetCustom && !actual.Levels.SequenceEqual(settings.Levels)))
                {
                    throw new InvalidOperationException("BlackShark microphone EQ readback did not match the requested state.");
                }

                return actual;
            }
            catch
            {
                if (touchedBands)
                {
                    try { await WriteAndVerifyMicBandsAsync(before.Levels, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception exception) when (IsExpectedReadFailure(exception) || exception is Win32Exception or UnauthorizedAccessException)
                    {
                        _diagnostic?.Invoke($"BlackShark microphone EQ band restore failed: {exception.Message}");
                    }
                }

                if (touchedPreset)
                {
                    try { await WriteAndVerifyMicPresetAsync(before.Preset, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception exception) when (IsExpectedReadFailure(exception) || exception is Win32Exception or UnauthorizedAccessException)
                    {
                        _diagnostic?.Invoke($"BlackShark microphone EQ preset restore failed: {exception.Message}");
                    }
                }

                throw;
            }
        }
        finally { SpeakerEqGate.Release(); }
    }

    private async Task WriteAndVerifyMicPresetAsync(byte preset, CancellationToken token)
    {
        await _transport.WriteAsync(
            CreateSetMicEqPreset(preset, _connection.Wireless), token).ConfigureAwait(false);
        byte? actual = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await ReadResponseAsync(
                CreateGetMicEqPreset(_connection.Wireless), token).ConfigureAwait(false);
            if (response is { CommandClass: GetMicEqPreset })
            {
                actual = ReadMicEqPreset(response.Arguments);
            }

            if (actual == preset) return;
            if (attempt < 2) await Task.Delay(120, token).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"BlackShark microphone EQ preset readback was {actual?.ToString() ?? "empty"}, expected {preset}.");
    }

    private async Task WriteAndVerifyMicBandsAsync(IReadOnlyList<int> levels, CancellationToken token)
    {
        await _transport.WriteAsync(
            CreateSetMicEqBands(levels, _connection.Wireless), token).ConfigureAwait(false);
        int[]? actual = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await ReadResponseAsync(
                CreateGetMicEqBands(_connection.Wireless), token).ConfigureAwait(false);
            if (response is { CommandClass: GetMicEqBands })
            {
                actual = ReadMicEqBands(response.Arguments);
            }

            if (actual is not null && actual.SequenceEqual(levels)) return;
            if (attempt < 2) await Task.Delay(120, token).ConfigureAwait(false);
        }

        throw new InvalidOperationException("BlackShark microphone EQ band readback did not match the requested curve.");
    }

    internal async Task<BlackSharkHyperSpeedMode> ReadHyperSpeedModeAsync(CancellationToken token)
    {
        if (!SupportsHyperSpeedMode(_connection.ProductId))
        {
            throw new NotSupportedException("HyperSpeed mode is only available on the V3 Pro wireless receiver.");
        }

        await SpeakerEqGate.WaitAsync(token).ConfigureAwait(false);
        try { return await ReadHyperSpeedModeCoreAsync(token).ConfigureAwait(false); }
        finally { SpeakerEqGate.Release(); }
    }

    private async Task<BlackSharkHyperSpeedMode> ReadHyperSpeedModeCoreAsync(CancellationToken token)
    {
        var response = await ReadResponseAsync(
            CreateGetHyperSpeedMode(_connection.Wireless), token).ConfigureAwait(false)
            ?? throw new IOException("BlackShark HyperSpeed mode did not return a response.");
        if (response.CommandClass != GetHyperSpeedMode)
        {
            throw new InvalidDataException("BlackShark HyperSpeed mode response has an unexpected class.");
        }

        return ReadHyperSpeedMode(response.Arguments);
    }

    internal async Task<BlackSharkHyperSpeedMode> SetHyperSpeedModeAsync(
        BlackSharkHyperSpeedMode mode,
        CancellationToken token = default)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        if (!SupportsHyperSpeedMode(_connection.ProductId))
        {
            throw new NotSupportedException("HyperSpeed mode is only available on the V3 Pro wireless receiver.");
        }

        await SpeakerEqGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var before = await ReadHyperSpeedModeCoreAsync(token).ConfigureAwait(false);
            if (before == mode) return before;
            try
            {
                await WriteAndVerifyHyperSpeedModeAsync(mode, token).ConfigureAwait(false);
                return mode;
            }
            catch
            {
                try { await WriteAndVerifyHyperSpeedModeAsync(before, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception exception) when (IsExpectedReadFailure(exception) || exception is Win32Exception or UnauthorizedAccessException)
                {
                    _diagnostic?.Invoke($"BlackShark HyperSpeed mode restore failed: {exception.Message}");
                }

                throw;
            }
        }
        finally { SpeakerEqGate.Release(); }
    }

    private async Task WriteAndVerifyHyperSpeedModeAsync(BlackSharkHyperSpeedMode mode, CancellationToken token)
    {
        await _transport.WriteAsync(
            CreateSetHyperSpeedMode(mode, _connection.Wireless), token).ConfigureAwait(false);
        BlackSharkHyperSpeedMode? actual = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await ReadResponseAsync(
                CreateGetHyperSpeedMode(_connection.Wireless), token).ConfigureAwait(false);
            if (response is { CommandClass: GetHyperSpeedMode })
            {
                actual = ReadHyperSpeedMode(response.Arguments);
            }

            if (actual == mode) return;
            if (attempt < 2) await Task.Delay(120, token).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"BlackShark HyperSpeed mode readback was {actual?.ToString() ?? "empty"}, expected {mode}.");
    }
}
