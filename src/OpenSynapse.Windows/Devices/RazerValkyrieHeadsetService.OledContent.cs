using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerValkyrieHeadsetService : IRazerOledContentService
{
    private sealed record CachedBillieContent(
        byte[] RawBinary,
        byte[] Guid,
        int? FrameIntervalMs);

    private readonly Dictionary<(RazerOledImageKind Kind, int HardwareSlot), CachedBillieContent>
        _billieContentCache = new();

    // AudioBillieT1Dongle (0568) is the only identity whose original bundle defines
    // flash image upload. The wired 0567 class has no such methods.
    public bool SupportsOledImageContent => _productId == 0x0568;

    public async Task<RazerOledStoredImageInfo> ReadOledImageInfoAsync(
        RazerOledImageKind kind,
        int userSlot,
        CancellationToken cancellationToken = default)
    {
        RequireBillieImageContent();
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
        RequireBillieImageContent();
        var hardwareSlot = RazerOledImageProtocol.ToHardwareSlot(request.Kind, request.UserSlot);
        var raw = request.RawBinary?.ToArray()
            ?? throw new ArgumentException("OLED image data is required.", nameof(request));
        var info = RazerOledImageProtocol.Validate(raw, request.Kind);
        var guid = request.Guid?.ToArray() ?? RazerOledImageProtocol.CreateGuid();
        RazerOledImageProtocol.ValidateGuid(guid);
        var transfer = RazerBillieOledFlashProtocol.BuildTransfer(
            request.Kind,
            hardwareSlot,
            raw,
            guid,
            request.FrameIntervalMs);
        var key = (request.Kind, hardwareSlot);
        var hadCachedPrevious = _billieContentCache.TryGetValue(key, out var previousCached);
        var previousInfo = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        progress?.Report(0);
        var lastSentPackets = 0;
        int totalPackets;
        try
        {
            totalPackets = await SendTransferAndVerifyAsync(
                transfer,
                request.Kind,
                request.UserSlot,
                hardwareSlot,
                info.Checksum,
                guid,
                request.FrameIntervalMs,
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
            var warning = string.Empty;
            if (lastSentPackets > 0 && hadCachedPrevious && previousCached is not null)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var previousTransfer = RazerBillieOledFlashProtocol.BuildTransfer(
                        request.Kind,
                        hardwareSlot,
                        previousCached.RawBinary,
                        previousCached.Guid,
                        previousCached.FrameIntervalMs);
                    var previousInfoRaw = RazerOledImageProtocol.Validate(
                        previousCached.RawBinary, request.Kind);
                    await SendTransferAndVerifyAsync(
                        previousTransfer,
                        request.Kind,
                        request.UserSlot,
                        hardwareSlot,
                        previousInfoRaw.Checksum,
                        previousCached.Guid,
                        previousCached.FrameIntervalMs,
                        progress: null,
                        packetSent: null,
                        recovery.Token).ConfigureAwait(false);
                    warning = "Upload failed; the previous content uploaded in this session was restored.";
                }
                catch (Exception recoveryException)
                {
                    _billieContentCache.Remove(key);
                    warning =
                        $"Upload failed and restoring cached previous content also failed: {recoveryException.Message}";
                }
            }
            else if (lastSentPackets > 0)
            {
                warning =
                    previousInfo.Valid
                        ? "Upload failed. The Billie protocol provides GUID/checksum readback only, not pixel readback, so the previous image could not be restored. Re-upload the slot before use."
                        : "Upload failed. The slot has no restorable previous image; re-upload the slot before use.";
            }

            // A restored slot is still a failed upload, so the caller must learn that
            // the previous content is back before it offers another attempt.
            throw new IOException(
                string.IsNullOrEmpty(warning)
                    ? exception.Message
                    : $"{exception.Message} {warning}",
                exception);
        }

        var verified = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        _billieContentCache[key] = new CachedBillieContent(raw, guid, request.FrameIntervalMs);
        progress?.Report(100);
        return new RazerOledContentUploadResult(
            request.Kind,
            request.UserSlot,
            hardwareSlot,
            info.FrameCount,
            totalPackets,
            guid,
            info.Checksum,
            verified.FramesPerSecond,
            PreviousContentRestored: false,
            PreviousContentUnknown: previousInfo.Valid && !hadCachedPrevious,
            Warning: null);
    }

    private async Task<int> SendTransferAndVerifyAsync(
        RazerOledFlashTransfer transfer,
        RazerOledImageKind kind,
        int userSlot,
        int hardwareSlot,
        uint expectedChecksum,
        byte[] guid,
        int? frameIntervalMs,
        IProgress<double>? progress,
        Action<int>? packetSent,
        CancellationToken cancellationToken)
    {
        await SendFlashPacketAsync(
            transfer.HeaderPacket,
            header: true,
            maxAttempts: 5,
            cancellationToken).ConfigureAwait(false);
        packetSent?.Invoke(1);
        var total = transfer.DataPackets.Count + 1;
        for (var index = 0; index < transfer.DataPackets.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendFlashPacketAsync(
                transfer.DataPackets[index],
                header: false,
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
                actual.Checksum == expectedChecksum &&
                actual.Guid is not null &&
                // The original client never calls the FPS command; GUID/checksum
                // equality is the verified acceptance condition.
                actual.Guid.AsSpan().SequenceEqual(guid))
            {
                return total;
            }
            verificationError =
                $"Billie OLED readback mismatch: valid={actual.Valid} checksum=0x{actual.Checksum?.ToString("X8") ?? "none"}.";
            if (attempt < 3)
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidDataException(
            verificationError ?? "Billie OLED image verification failed after upload.");
    }

    private async Task SendFlashPacketAsync(
        byte[] packet,
        bool header,
        int maxAttempts,
        CancellationToken cancellationToken)
    {
        var report = RazerBillieOledFlashProtocol.WrapReport(packet);
        var command = OledFlashWire.Command(packet);
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await _transport.QueryAsync(
                report,
                candidate => RazerBillieOledFlashProtocol.TryParseResponse(
                    candidate, command, out _),
                cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                if (attempt < maxAttempts)
                {
                    await Task.Delay(header ? 300 : 20, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new IOException(
                    $"Billie OLED flash command 0x{command:X2} timed out after {maxAttempts} attempt(s).");
            }

            if (!RazerBillieOledFlashProtocol.TryParseResponse(
                    response, command, out var status))
            {
                throw new InvalidDataException(
                    $"Billie OLED flash response did not match command 0x{command:X2}.");
            }
            switch (status)
            {
                case RazerOledFlashStatus.Success:
                    return;
                case RazerOledFlashStatus.Busy:
                case RazerOledFlashStatus.Failed when attempt < maxAttempts:
                    await Task.Delay(header ? 200 : 20, cancellationToken).ConfigureAwait(false);
                    break;
                case RazerOledFlashStatus.Unsupported:
                    throw new NotSupportedException(
                        $"Billie OLED flash command 0x{command:X2} is not supported by this firmware.");
                default:
                    throw new IOException(
                        $"Billie OLED flash command 0x{command:X2} failed with status 0x{(byte)status:X2}.");
            }
        }
        throw new IOException($"Billie OLED flash command 0x{command:X2} did not succeed.");
    }

    private async Task<RazerOledStoredImageInfo> ReadOledImageInfoCoreAsync(
        RazerOledImageKind kind,
        int userSlot,
        int hardwareSlot,
        CancellationToken cancellationToken)
    {
        var imageType = RazerOledImageProtocol.ToImageType(kind);
        // The original client writes animation data to hardware slot user+2 but reads
        // the stored GUID with the user index; keep the same split or verification
        // compares against the wrong slot's identity.
        var readSlot = kind == RazerOledImageKind.Animation
            ? userSlot
            : hardwareSlot;
        var identityData = await QueryOledAsync(
            RazerBillieOledProtocol.GetImageGuid,
            [imageType, checked((byte)readSlot)],
            "read OLED image GUID",
            cancellationToken).ConfigureAwait(false);
        var identity = RazerBillieOledProtocol.ReadImageIdentity(identityData);
        if (identity.ImageType != imageType || identity.ImageIndex != readSlot)
        {
            throw new InvalidDataException(
                $"Billie OLED image GUID response identifies {identity.ImageType}/{identity.ImageIndex}, " +
                $"expected {imageType}/{readSlot}.");
        }

        var checksumData = await QueryOledAsync(
            RazerBillieOledProtocol.GetImageChecksum,
            [imageType, checked((byte)readSlot)],
            "read OLED image checksum",
            cancellationToken).ConfigureAwait(false);
        var checksum = RazerBillieOledProtocol.ReadImageChecksum(checksumData);
        if (checksum.ImageType != imageType || checksum.ImageIndex != readSlot)
        {
            throw new InvalidDataException(
                $"Billie OLED image checksum response identifies {checksum.ImageType}/{checksum.ImageIndex}, " +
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

    private void RequireBillieImageContent()
    {
        if (!SupportsOledImageContent)
        {
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the verified AudioBillieT1Dongle OLED flash path. " +
                "The wired 0567 class has no image upload method.");
        }
    }
}
