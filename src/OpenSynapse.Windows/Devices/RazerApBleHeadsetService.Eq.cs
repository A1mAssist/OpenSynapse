using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerApBleEqualizer(byte Preset, byte Group, byte[]? Bands);

public sealed partial class RazerApBleHeadsetService
{
    public async Task<RazerApBleEqualizer> ReadEqualizerAsync(
        RazerApBleAudioDeviceType type, bool includeBands = true, CancellationToken cancellationToken = default)
    {
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preset = await ReadEqPresetPayloadAsync(type, null, _timeout, cancellationToken).ConfigureAwait(false);
            var bands = includeBands ? await ReadEqBandsCoreAsync(type, cancellationToken).ConfigureAwait(false) : null;
            return new(preset[3], preset[2], bands);
        }
        finally { _eqGate.Release(); }
    }

    private async Task<byte[]> ReadEqBandsCoreAsync(RazerApBleAudioDeviceType type, CancellationToken token) =>
        RazerApBleProtocol.ReadCustomEq(await ReadAsync(RazerApBleProtocol.EqCustomGet,
            [_profile, (byte)type], "custom EQ", token, _timeout).ConfigureAwait(false), type);

    public async Task SetCustomEqAsync(byte[] bands, RazerApBleAudioDeviceType type = RazerApBleAudioDeviceType.Speaker,
        byte group = 0, CancellationToken cancellationToken = default)
    {
        var requested = RazerApBleProtocol.CreateCustomEqPayload(_profile, type, bands);
        var custom = type == RazerApBleAudioDeviceType.Speaker ? (byte)31 : (byte)63;
        if (type == RazerApBleAudioDeviceType.Sidetone) throw new NotSupportedException("Sidetone has no custom EQ preset.");
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previousPreset = await ReadEqPresetPayloadAsync(type, group, _timeout, cancellationToken).ConfigureAwait(false);
            var previousBands = await ReadEqBandsCoreAsync(type, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await WriteAndVerifyEqPresetAsync([(byte)type, group, custom], cancellationToken).ConfigureAwait(false);
                await WriteAndVerifyEqBandsAsync(type, requested, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                try
                {
                    await WriteAndVerifyEqBandsAsync(type,
                        RazerApBleProtocol.CreateCustomEqPayload(_profile, type, previousBands), CancellationToken.None).ConfigureAwait(false);
                    await WriteAndVerifyEqPresetAsync(previousPreset[1..4], CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception rollback)
                {
                    throw new IOException("AP-BLE custom EQ failed and rollback could not be confirmed.",
                        new AggregateException(failure, rollback));
                }
                throw;
            }
        }
        finally { _eqGate.Release(); }
    }

    private async Task WriteAndVerifyEqBandsAsync(RazerApBleAudioDeviceType type, byte[] requested, CancellationToken token)
    {
        await WriteAsync(RazerApBleProtocol.EqCustomSet, requested, "custom EQ", token).ConfigureAwait(false);
        var actual = await ReadEqBandsCoreAsync(type, token).ConfigureAwait(false);
        if (!actual.SequenceEqual(requested.Skip(2)))
            throw new IOException("AP-BLE custom EQ readback did not match the requested bands.");
    }
}
