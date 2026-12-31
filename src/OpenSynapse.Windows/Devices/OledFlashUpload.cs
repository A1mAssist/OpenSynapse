using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed record CachedOledContent(byte[] RawBinary, byte[] Guid, uint Checksum, int? FrameIntervalMs);

// The device has one pending flash header across all slots. A per-packet gate is not enough.
internal sealed class OledFlashLease : IDisposable
{
    private readonly SemaphoreSlim _gate;

    internal static SemaphoreSlim For(string path) => HidEndpointGate.For($"OLED flash:{path}");

    internal OledFlashLease(SemaphoreSlim gate, CancellationToken token)
    {
        if (!gate.Wait(0, token)) throw new InvalidOperationException("An OLED upload is already in progress on this device.");
        _gate = gate;
    }

    public void Dispose() => _gate.Release();
}

// One upload and, only if the caller owns cached content for this slot, its compensation.
internal sealed class OledFlashUpload(
    OledFlashWire wire,
    Func<byte[], Func<byte[], bool>, CancellationToken, Task<byte[]?>> exchange,
    Func<CancellationToken, Task<RazerOledStoredImageInfo>> read,
    string flashLabel,
    string readbackLabel)
{
    internal bool PartialWrite { get; private set; }

    internal async Task<int> SendAndVerifyAsync(RazerOledFlashTransfer transfer, IProgress<double>? progress,
        CancellationToken token)
    {
        await SendAsync(transfer.HeaderPacket, wire.HeaderRetry, token).ConfigureAwait(false);
        var total = transfer.DataPackets.Count + 1;
        PartialWrite = transfer.DataPackets.Count > 0;
        for (var index = 0; index < transfer.DataPackets.Count; index++)
        {
            await SendAsync(transfer.DataPackets[index], OledFlashWire.DataRetry, token).ConfigureAwait(false);
            if (index + 1 == transfer.DataPackets.Count) PartialWrite = false;
            progress?.Report(100d * (index + 1) / total);
        }

        // Poll only the identity and checksum. A stale read must never replay a flash write.
        var verification = new HidReportEngine(1, OledFlashWire.VerificationReads);
        await verification.ExchangeAsync(null, VerifyAsync, token).ConfigureAwait(false);
        return total;

        async ValueTask<HidReply> VerifyAsync()
        {
            var actual = await read(token).ConfigureAwait(false);
            if (actual.Matches(transfer.Guid, transfer.Checksum))
                return new(actual.Guid);
            if (verification.Read == verification.ReadLimit)
                throw new InvalidDataException(
                    $"{readbackLabel} readback mismatch: valid={actual.Valid} checksum=0x{actual.Checksum?.ToString("X8") ?? "none"}.");
            await Task.Delay(wire.VerificationDelayMs, token).ConfigureAwait(false);
            return HidReply.ReadAgain;
        }
    }

    // After verification a changed slot may belong to another writer. Never compensate this read.
    internal async Task<RazerOledStoredImageInfo> ReadFinalAsync(RazerOledFlashTransfer transfer, CancellationToken token)
    {
        var final = await read(token).ConfigureAwait(false);
        if (!final.Matches(transfer.Guid, transfer.Checksum))
            throw new InvalidDataException($"{readbackLabel} slot changed after verification. Check the slot before retrying.");
        return final;
    }

    private async Task SendAsync(byte[] packet, OledFlashWire.Retry retry, CancellationToken token)
    {
        var report = wire.WrapReport(packet);
        var command = OledFlashWire.Command(packet);
        var engine = new HidReportEngine(retry.Attempts, 1);
        if (await engine.ExchangeAsync(null, ExchangeAsync, token).ConfigureAwait(false) is null)
            throw new IOException($"{flashLabel} flash command 0x{command:X2} did not succeed.");

        bool Matches(byte[] candidate) => wire.TryParseResponse(candidate, command, out _);

        async ValueTask<HidReply> ExchangeAsync()
        {
            var response = await exchange(report, Matches, token).ConfigureAwait(false);
            if (response is null)
            {
                if (engine.Attempt == retry.Attempts)
                    throw new IOException($"{flashLabel} flash command 0x{command:X2} timed out after {retry.Attempts} attempt(s).");
                await Task.Delay(retry.TimeoutDelayMs, token).ConfigureAwait(false);
                return HidReply.SendAgain;
            }
            if (!wire.TryParseResponse(response, command, out var status))
                throw new InvalidDataException($"{flashLabel} flash response did not match command 0x{command:X2}.");
            switch (status)
            {
                case RazerOledFlashStatus.Success:
                    return new(response);
                case RazerOledFlashStatus.Busy:
                case RazerOledFlashStatus.Failed when engine.Attempt < retry.Attempts:
                    await Task.Delay(retry.StatusDelayMs, token).ConfigureAwait(false);
                    return HidReply.SendAgain;
                case RazerOledFlashStatus.Unsupported:
                    throw new NotSupportedException($"{flashLabel} flash command 0x{command:X2} is not supported by this firmware.");
                default:
                    throw new IOException($"{flashLabel} flash command 0x{command:X2} failed with status 0x{(byte)status:X2}.");
            }
        }
    }
}
