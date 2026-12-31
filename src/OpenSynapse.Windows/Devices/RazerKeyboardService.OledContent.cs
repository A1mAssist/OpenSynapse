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

        // The feature and flash collections may have distinct interface paths. Keep both
        // admitted until the last readback or compensation and disposal of the owned transport.
        cancellationToken.ThrowIfCancellationRequested();
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        using var flashMaintenance = string.IsNullOrWhiteSpace(_oledFlashDevicePath) ? null
            : RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_oledFlashDevicePath);
        await using var ownedTransport = CreateOwnedFlashTransport();
        var transport = _oledFlashTransport ?? ownedTransport;
        if (transport is null)
            throw new NotSupportedException("The 02B3 OLED flash HID endpoint is not available.");

        var previousInfo = await ReadOledImageInfoCoreAsync(
            request.Kind, request.UserSlot, hardwareSlot, cancellationToken).ConfigureAwait(false);
        var hadCachedPrevious = s_oledContentCache.TryGetValue(cacheKey, out var previousCached);
        progress?.Report(0);
        var upload = new OledFlashUpload(RazerBlackWidowOledFlashProtocol.Wire, transport.ExchangeAsync,
            token => ReadOledImageInfoCoreAsync(request.Kind, request.UserSlot, hardwareSlot, token),
            "02B3 OLED", "OLED");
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
            if (upload.HeaderAccepted && hadCachedPrevious && previousCached is not null)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(OledFlashWire.RecoveryTimeoutMs);
                    var previousTransfer = RazerBlackWidowOledFlashProtocol.BuildTransfer(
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
                    s_oledContentCache.TryRemove(cacheKey, out _);
                    warning =
                        $"Upload failed and restoring cached previous content also failed: {recoveryException.Message}";
                }
            }
            else if (upload.HeaderAccepted)
            {
                warning =
                    previousInfo.Valid
                        ? "Upload failed. This device provides GUID/checksum readback only, not pixel readback, so the previous image could not be restored. Re-upload the slot before use."
                        : "Upload failed. The slot has no restorable previous image; re-upload the slot before use.";
            }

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
