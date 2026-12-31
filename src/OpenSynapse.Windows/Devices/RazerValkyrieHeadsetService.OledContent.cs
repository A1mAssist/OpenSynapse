using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerValkyrieHeadsetService : IRazerOledContentService
{
    private readonly string? _oledDevicePath;
    private readonly SemaphoreSlim _oledUploadGate = new(1, 1);
    private readonly Dictionary<(RazerOledImageKind Kind, int HardwareSlot), CachedOledContent>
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
        using var lease = new OledFlashLease(_oledUploadGate, cancellationToken);
        // Maintenance must drain the whole upload, not just the current packet.
        using var maintenance = _oledDevicePath is null ? null
            : RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_oledDevicePath);
        var previousInfo = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        var hadCachedPrevious = _billieContentCache.TryGetValue(key, out var previousCached) &&
            previousInfo.Matches(previousCached.Guid, previousCached.Checksum);
        progress?.Report(0);
        var upload = new OledFlashUpload(RazerBillieOledFlashProtocol.Wire, _transport.QueryAsync,
            token => ReadOledImageInfoCoreAsync(request.Kind, request.UserSlot, hardwareSlot, token),
            "Billie OLED", "Billie OLED");
        int totalPackets;
        try
        {
            totalPackets = await upload.SendAndVerifyAsync(transfer, progress, cancellationToken).ConfigureAwait(false);
        }
        // Cancellation and unsupported commands never authorize more writes.
        catch (Exception exception) when (exception is not (OperationCanceledException or NotSupportedException))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var warning = string.Empty;
            if (upload.PartialWrite && hadCachedPrevious && previousCached is not null)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(OledFlashWire.RecoveryTimeoutMs);
                    var previousTransfer = RazerBillieOledFlashProtocol.BuildTransfer(
                        request.Kind,
                        hardwareSlot,
                        previousCached.RawBinary,
                        previousCached.Guid,
                        previousCached.FrameIntervalMs);
                    await upload.SendAndVerifyAsync(previousTransfer, progress: null, recovery.Token).ConfigureAwait(false);
                    warning = "Upload failed; the previous content uploaded in this session was restored.";
                }
                catch (Exception recoveryException)
                {
                    _billieContentCache.Remove(key);
                    warning =
                        $"Upload failed and restoring cached previous content also failed: {recoveryException.Message}";
                }
            }
            else if (upload.PartialWrite)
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

        var verified = await upload.ReadFinalAsync(transfer, cancellationToken).ConfigureAwait(false);
        _billieContentCache[key] = new(raw, transfer.Guid, transfer.Checksum, request.FrameIntervalMs);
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
