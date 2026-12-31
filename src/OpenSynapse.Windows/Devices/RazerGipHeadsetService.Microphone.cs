using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerGipHeadsetService
{
    public async Task<RazerHeadsetEqualizerState> ReadMicEqualizerAsync(CancellationToken token = default)
    {
        var commands = RazerGipHeadsetProtocol.MicEqCommands(_productId);
        var prefix = RazerGipHeadsetProtocol.MicEqOffset(_productId);
        var count = RazerGipHeadsetProtocol.EqBandCount(_productId);
        var preset = await ReadMicPayloadAsync(commands.PresetRead, 1, token).ConfigureAwait(false);
        var bands = await ReadMicPayloadAsync(commands.BandsRead, count, token).ConfigureAwait(false);
        return new(preset[prefix], bands.AsSpan(prefix, count).ToArray());
    }

    public async Task SetMicEqualizerAsync(byte? preset, IReadOnlyList<byte>? bands, CancellationToken token = default)
    {
        var commands = RazerGipHeadsetProtocol.MicEqCommands(_productId);
        if (preset.HasValue && !RazerGipHeadsetProtocol.MicEqPresets(_productId).Contains(preset.Value))
            throw new ArgumentOutOfRangeException(nameof(preset));
        var count = RazerGipHeadsetProtocol.EqBandCount(_productId);
        if (bands is not null && bands.Count != count) throw new ArgumentException("Incorrect microphone EQ band count.", nameof(bands));
        var requested = bands?.ToArray();
        var prefix = RazerGipHeadsetProtocol.MicEqOffset(_productId);
        await _eqGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var oldPreset = await ReadMicPayloadAsync(commands.PresetRead, 1, token).ConfigureAwait(false);
            var oldBands = await ReadMicPayloadAsync(commands.BandsRead, count, token).ConfigureAwait(false);
            var nextPreset = oldPreset.ToArray();
            if (preset.HasValue) nextPreset[prefix] = preset.Value;
            else if (requested is not null && RazerGipHeadsetProtocol.MicEqHasCustom(_productId))
                nextPreset[prefix] = RazerGipHeadsetProtocol.MicEqPresets(_productId)[^1];
            var nextBands = oldBands.ToArray();
            requested?.CopyTo(nextBands, prefix);
            try
            {
                await WriteAsync(commands.PresetWrite, nextPreset, token).ConfigureAwait(false);
                if (requested is not null) await WriteAsync(commands.BandsWrite, nextBands, token).ConfigureAwait(false);
                var actual = await ReadMicEqualizerAsync(token).ConfigureAwait(false);
                if (actual.Preset != nextPreset[prefix] || requested is not null && !actual.Bands!.SequenceEqual(requested))
                    throw new IOException("Microphone EQ readback did not match the requested preset/curve.");
            }
            catch (Exception failure)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await WriteAsync(commands.BandsWrite, oldBands, recovery.Token).ConfigureAwait(false);
                    await WriteAsync(commands.PresetWrite, oldPreset, recovery.Token).ConfigureAwait(false);
                    var restored = await ReadMicEqualizerAsync(recovery.Token).ConfigureAwait(false);
                    if (restored.Preset != oldPreset[prefix] || !restored.Bands!.SequenceEqual(oldBands.Skip(prefix)))
                        throw new IOException("Microphone EQ rollback readback did not match.");
                }
                catch (Exception rollback) { throw new IOException("Microphone EQ failed and could not be restored.", new AggregateException(failure, rollback)); }
                throw;
            }
        }
        finally { _eqGate.Release(); }
    }

    private async Task<byte[]> ReadMicPayloadAsync(ushort command, int count, CancellationToken token)
    {
        var prefix = RazerGipHeadsetProtocol.MicEqOffset(_productId);
        var payload = await ExchangeAsync(command,
            RazerGipHeadsetProtocol.CreateWrite(_productId, command, prefix > 0 ? new byte[count + prefix] : []), token).ConfigureAwait(false);
        if (payload.Length < prefix + count) throw new InvalidDataException("Microphone EQ reply is incomplete.");
        return payload[..(prefix + count)];
    }
}
