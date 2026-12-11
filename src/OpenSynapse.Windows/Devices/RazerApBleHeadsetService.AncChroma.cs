using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerApBleHeadsetService
{
    public async Task<(byte Mode, byte Level)> ReadAncAsync(CancellationToken token = default) =>
        RazerApBleProtocol.ReadAnc(await ReadAsync(RazerApBleProtocol.AncGet, [_profile], "ANC", token, _timeout).ConfigureAwait(false));

    public async Task<(byte Mode, byte Level)> SetAncVerifiedAsync(byte mode, byte level, CancellationToken token = default)
    {
        if (mode is not (0 or 1 or 0x50) || level > 10 || mode == 0x50 && level != 0)
            throw new ArgumentOutOfRangeException(nameof(mode));
        await _controlGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var previous = await ReadAncAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            try { await WriteAndVerifyAsync(mode, level, token).ConfigureAwait(false); }
            catch (Exception failure)
            {
                try { await WriteAndVerifyAsync(previous.Mode, previous.Level, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback) { throw new IOException("AP-BLE ANC recovery failed.", new AggregateException(failure, rollback)); }
                throw;
            }
            return previous;
        }
        finally { _controlGate.Release(); }

        async Task WriteAndVerifyAsync(byte nextMode, byte nextLevel, CancellationToken cancellation)
        {
            await SetAncAsync(nextMode, nextLevel, cancellation).ConfigureAwait(false);
            if (await ReadAncAsync(cancellation).ConfigureAwait(false) != (nextMode, nextLevel))
                throw new IOException("AP-BLE ANC readback did not match the requested mode/level.");
        }
    }

    public async Task<byte[]> ReadChromaPayloadAsync(CancellationToken token = default)
    {
        var data = await ReadAsync(RazerApBleProtocol.ChromaModeGet, [], "Chroma", token, _timeout).ConfigureAwait(false);
        ValidateChroma(data);
        var restored = new byte[Math.Max(10, data.Length)];
        data.CopyTo(restored, 0);
        return restored;
    }

    public async Task<byte[]> SetChromaPayloadAsync(byte[] requested, CancellationToken token = default)
    {
        if (OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled)
        {
            return requested;
        }

        ValidateChroma(requested);
        await _controlGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var previous = await ReadChromaPayloadAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            try { await WriteAndVerifyAsync(requested, token).ConfigureAwait(false); }
            catch (Exception failure)
            {
                try { await WriteAndVerifyAsync(previous, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback) { throw new IOException("AP-BLE Chroma recovery failed.", new AggregateException(failure, rollback)); }
                throw;
            }
            return previous;
        }
        finally { _controlGate.Release(); }

        async Task WriteAndVerifyAsync(byte[] payload, CancellationToken cancellation)
        {
            await WriteAsync(RazerApBleProtocol.ChromaModeSet, [_profile, 0, .. payload], "Chroma", cancellation).ConfigureAwait(false);
            var actual = await ReadChromaPayloadAsync(cancellation).ConfigureAwait(false);
            var meaningfulLength = ValidateChroma(payload);
            if (!actual.Take(meaningfulLength).SequenceEqual(payload.Take(meaningfulLength)))
                throw new IOException("AP-BLE Chroma readback did not match the requested effect/colors.");
        }
    }

    internal static int ValidateChroma(ReadOnlySpan<byte> data)
    {
        // APBLEChroma.init(data:) 0x7D2C10: each effect has its own required fields.
        var length = data.Length == 0 ? 0 : (RazerApBleChromaEffect)data[0] switch
        {
            RazerApBleChromaEffect.Off => 1,
            RazerApBleChromaEffect.Static => 7,
            RazerApBleChromaEffect.Breathing when data.Length >= 4 && data[3] <= 2 => 4 + data[3] * 3,
            RazerApBleChromaEffect.Spectrum or RazerApBleChromaEffect.Wave => 3,
            _ => 0,
        };
        if (length == 0 || data.Length < length)
            throw new InvalidDataException("AP-BLE Chroma reply cannot be restored safely.");
        return length;
    }
}
