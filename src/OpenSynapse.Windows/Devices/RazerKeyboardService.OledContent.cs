using System.Collections.Concurrent;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService : IRazerOledContentService
{
    private sealed record CachedOledContent(
        byte[] RawBinary,
        byte[] Guid,
        int? FrameIntervalMs);

    private static readonly ConcurrentDictionary<string, CachedOledContent> s_oledContentCache =
        new(StringComparer.OrdinalIgnoreCase);

    public bool SupportsOledImageContent =>
        SupportsOledConfiguration &&
        (_oledFlashTransport is not null || !string.IsNullOrWhiteSpace(_oledFlashDevicePath));

    public async Task<RazerOledStoredImageInfo> ReadOledImageInfoAsync(
        RazerOledImageKind kind,
        int userSlot,
        CancellationToken cancellationToken = default)
    {
        RequireOledImageContent();
        var hardwareSlot = RazerOledImageProtocol.ToHardwareSlot(kind, userSlot);
        return await ReadOledImageInfoCoreAsync(
            kind, userSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RazerOledContentUploadResult> UploadOledContentAsync(
        RazerOledContentUploadRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireOledImageContent();
        var hardwareSlot = RazerOledImageProtocol.ToHardwareSlot(request.Kind, request.UserSlot);
        var raw = request.RawBinary?.ToArray()
            ?? throw new ArgumentException("OLED image data is required.", nameof(request));
        var info = RazerOledImageProtocol.Validate(raw, request.Kind);
        var guid = request.Guid?.ToArray() ?? RazerOledImageProtocol.CreateGuid();
        RazerOledImageProtocol.ValidateGuid(guid);
        var transfer = RazerBlackWidowOledFlashProtocol.BuildTransfer(
            request.Kind,
            hardwareSlot,
            raw,
            guid,
            request.FrameIntervalMs);
        var cacheKey = OledCacheKey(request.Kind, hardwareSlot);

        await using var ownedTransport = CreateOwnedFlashTransport();
        var transport = _oledFlashTransport ?? ownedTransport;
        if (transport is null)
            throw new NotSupportedException("The 02B3 OLED flash HID endpoint is not available.");

        var previousInfo = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        var hadCachedPrevious = s_oledContentCache.TryGetValue(cacheKey, out var previousCached);
        progress?.Report(0);
        var lastSentPackets = 0;
        int totalPackets;
        try
        {
            totalPackets = await SendTransferAndVerifyAsync(
                transport,
                request.Kind,
                request.UserSlot,
                hardwareSlot,
                raw,
                info,
                guid,
                request.FrameIntervalMs,
                transfer,
                progress,
                count => lastSentPackets = count,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The original client stops sending on cancel and leaves the slot as it is.
            // A rollback here would keep writing hardware after the user asked to stop.
            throw;
        }
        catch (NotSupportedException)
        {
            // The firmware rejected the flash command itself. Callers gate the
            // capability on this type, so it must not be masked as a transfer error.
            throw;
        }
        catch (Exception exception)
        {
            var restored = false;
            var warning = string.Empty;
            if (lastSentPackets > 0 && hadCachedPrevious && previousCached is not null)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var previousTransfer = RazerBlackWidowOledFlashProtocol.BuildTransfer(
                        request.Kind,
                        hardwareSlot,
                        previousCached.RawBinary,
                        previousCached.Guid,
                        previousCached.FrameIntervalMs);
                    await SendTransferAndVerifyAsync(
                        transport,
                        request.Kind,
                        request.UserSlot,
                        hardwareSlot,
                        previousCached.RawBinary,
                        RazerOledImageProtocol.Validate(previousCached.RawBinary, request.Kind),
                        previousCached.Guid,
                        previousCached.FrameIntervalMs,
                        previousTransfer,
                        progress: null,
                        packetSent: null,
                        recovery.Token).ConfigureAwait(false);
                    restored = true;
                    warning = "Upload failed; the previous content uploaded in this session was restored.";
                }
                catch (Exception recoveryException)
                {
                    s_oledContentCache.TryRemove(cacheKey, out _);
                    warning =
                        $"Upload failed and restoring cached previous content also failed: {recoveryException.Message}";
                }
            }
            else if (lastSentPackets > 0)
            {
                warning =
                    previousInfo.Valid
                        ? "Upload failed. This device provides GUID/checksum readback only, not pixel readback, so the previous image could not be restored. Re-upload the slot before use."
                        : "Upload failed. The slot has no restorable previous image; re-upload the slot before use.";
            }

            if (restored)
                throw new IOException($"{exception.Message} {warning}", exception);
            throw new IOException(
                string.IsNullOrEmpty(warning) ? exception.Message : $"{exception.Message} {warning}",
                exception);
        }

        var verified = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        var fps = verified.FramesPerSecond;
        s_oledContentCache[cacheKey] = new CachedOledContent(raw, guid, request.FrameIntervalMs);
        progress?.Report(100);
        return new RazerOledContentUploadResult(
            request.Kind,
            request.UserSlot,
            hardwareSlot,
            info.FrameCount,
            totalPackets,
            guid,
            info.Checksum,
            fps,
            PreviousContentRestored: false,
            PreviousContentUnknown: previousInfo.Valid && !hadCachedPrevious,
            Warning: null);
    }

    public async Task SetOledAudioMeterAsync(
        byte visualizerType,
        ReadOnlyMemory<byte> amplitudes,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (visualizerType > 2)
            throw new ArgumentOutOfRangeException(nameof(visualizerType), visualizerType,
                "OLED visualizer type must be 0..2.");
        if (amplitudes.Length != 32)
            throw new ArgumentException("OLED audio meter requires 32 amplitudes.", nameof(amplitudes));
        var payload = new byte[33];
        payload[0] = visualizerType;
        amplitudes.Span.CopyTo(payload.AsSpan(1));
        await SendOledWriteOnlyAsync(
            RazerOledProtocol.CreateSetAudioMeterRequest(NextTransactionId(), payload),
            "update audio meter",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The original middleware sends the audio-meter update with response disabled
    /// (sendCommand(…, false)). The firmware answers nothing, so a query would time
    /// out every frame; a fire-and-forget write is the verified behavior.
    /// </summary>
    private async Task SendOledWriteOnlyAsync(
        byte[] request,
        string label,
        CancellationToken cancellationToken)
    {
        await using var session = await _transport.OpenSessionAsync(
            _devicePath, cancellationToken).ConfigureAwait(false);
        _diagnostic?.Invoke(
            $"keyboard {label}: write-only size={request[6]}, class=0x{request[7]:X2}, command=0x{request[8]:X2}");
        await session.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> SendTransferAndVerifyAsync(
        IRazerOledFlashTransport transport,
        RazerOledImageKind kind,
        int userSlot,
        int hardwareSlot,
        byte[] raw,
        RazerOledRawImageInfo info,
        byte[] guid,
        int? frameIntervalMs,
        RazerOledFlashTransfer transfer,
        IProgress<double>? progress,
        Action<int>? packetSent,
        CancellationToken cancellationToken)
    {
        await SendFlashPacketAsync(
            transport,
            transfer.HeaderPacket,
            maxAttempts: 4,
            cancellationToken).ConfigureAwait(false);
        packetSent?.Invoke(1);
        var total = transfer.DataPackets.Count + 1;
        for (var index = 0; index < transfer.DataPackets.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendFlashPacketAsync(
                transport,
                transfer.DataPackets[index],
                maxAttempts: 4,
                cancellationToken).ConfigureAwait(false);
            packetSent?.Invoke(index + 2);
            progress?.Report(100d * (index + 1) / total);
        }

        string? verificationError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var actual = await ReadOledImageInfoCoreAsync(
                kind, userSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
            if (actual.Valid &&
                actual.Checksum == info.Checksum &&
                actual.Guid is not null &&
                actual.Guid.AsSpan().SequenceEqual(guid))
            {
                // 0x90 (checksum) and 0x91 (FPS) exist in the original bundles but are
                // never called by the original client, so a missing FPS value is not a
                // hard failure; GUID/checksum equality is the verified acceptance test.
                return total;
            }
            else
            {
                verificationError =
                    $"OLED readback mismatch: valid={actual.Valid} checksum=0x{actual.Checksum?.ToString("X8") ?? "none"}.";
            }
            if (attempt < 3)
                await Task.Delay(60, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidDataException(
            verificationError ?? "OLED image verification failed after upload.");
    }

    private async Task SendFlashPacketAsync(
        IRazerOledFlashTransport transport,
        byte[] packet,
        int maxAttempts,
        CancellationToken cancellationToken)
    {
        var output = new byte[RazerBlackWidowOledFlashProtocol.OutputReportLength];
        output[0] = RazerBlackWidowOledFlashProtocol.ReportId;
        packet.CopyTo(output.AsSpan(1));
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await transport.ExchangeAsync(
                output,
                candidate => candidate.Length >= 2 &&
                    candidate[0] == packet[0] &&
                    candidate.Length == RazerBlackWidowOledFlashProtocol.ResponseLength,
                cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                if (attempt < maxAttempts)
                {
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new IOException(
                    $"02B3 OLED flash command 0x{packet[0]:X2} timed out after {maxAttempts} attempt(s).");
            }

            var status = RazerBlackWidowOledFlashProtocol.ParseResponse(response, packet[0]);
            switch (status)
            {
                case RazerOledFlashStatus.Success:
                    return;
                case RazerOledFlashStatus.Busy:
                case RazerOledFlashStatus.Failed when attempt < maxAttempts:
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                    break;
                case RazerOledFlashStatus.Unsupported:
                    throw new NotSupportedException(
                        $"02B3 OLED flash command 0x{packet[0]:X2} is not supported by this firmware.");
                default:
                    throw new IOException(
                        $"02B3 OLED flash command 0x{packet[0]:X2} failed with status 0x{(byte)status:X2}.");
            }
        }
        throw new IOException($"02B3 OLED flash command 0x{packet[0]:X2} did not succeed.");
    }

    private async Task<RazerOledStoredImageInfo> ReadOledImageInfoCoreAsync(
        RazerOledImageKind kind,
        int userSlot,
        int hardwareSlot,
        CancellationToken cancellationToken)
    {
        var imageType = RazerOledImageProtocol.ToImageType(kind);
        // The original client writes animation frames to hardware slot user+2 but
        // reads the stored GUID/checksum with the user index; mirror that split.
        var readSlot = kind == RazerOledImageKind.Animation
            ? userSlot
            : hardwareSlot;
        var identityResponse = await QueryOledAsync(
            RazerOledProtocol.CreateGetImageGuidRequest(
                NextTransactionId(), imageType, checked((byte)readSlot)),
            "read OLED image GUID",
            cancellationToken).ConfigureAwait(false);
        var identity = RazerOledProtocol.ReadImageIdentity(identityResponse);
        if (identity.ImageType != imageType || identity.ImageIndex != readSlot)
        {
            throw new InvalidDataException(
                $"OLED image GUID response identifies {identity.ImageType}/{identity.ImageIndex}, " +
                $"expected {imageType}/{readSlot}.");
        }

        var checksumResponse = await QueryOledAsync(
            RazerOledProtocol.CreateGetImageChecksumRequest(
                NextTransactionId(), imageType, checked((byte)readSlot)),
            "read OLED image checksum",
            cancellationToken).ConfigureAwait(false);
        var checksum = RazerOledProtocol.ReadImageChecksum(checksumResponse);
        if (checksum.ImageType != imageType || checksum.ImageIndex != readSlot)
        {
            throw new InvalidDataException(
                $"OLED image checksum response identifies {checksum.ImageType}/{checksum.ImageIndex}, " +
                $"expected {imageType}/{readSlot}.");
        }

        return new RazerOledStoredImageInfo(
            kind,
            userSlot,
            hardwareSlot,
            checksum.Valid,
            identity.Guid,
            checksum.Valid ? checksum.Checksum : null,
            null);
    }

    private IRazerOledFlashTransport? CreateOwnedFlashTransport() =>
        _oledFlashTransport is null && !string.IsNullOrWhiteSpace(_oledFlashDevicePath)
            ? new RazerOledFlashTransport(_oledFlashDevicePath, _diagnostic)
            : null;

    private string OledCacheKey(RazerOledImageKind kind, int hardwareSlot) =>
        $"{_devicePath}|{kind}|{hardwareSlot}";

    private void RequireOledImageContent()
    {
        if (!SupportsOledImageContent)
        {
            throw new NotSupportedException(
                $"Keyboard {_productId:X4} does not expose a verified 02B3/02B4 OLED image flash endpoint.");
        }
    }
}
