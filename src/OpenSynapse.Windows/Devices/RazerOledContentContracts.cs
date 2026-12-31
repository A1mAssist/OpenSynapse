using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerOledStoredImageInfo(
    RazerOledImageKind Kind,
    int UserSlot,
    int HardwareSlot,
    bool Valid,
    byte[]? Guid,
    uint? Checksum,
    byte? FramesPerSecond)
{
    internal bool Matches(byte[] guid, uint checksum) =>
        Valid && Checksum == checksum && Guid is not null && Guid.AsSpan().SequenceEqual(guid);
}

public sealed record RazerOledContentUploadRequest(
    RazerOledImageKind Kind,
    int UserSlot,
    byte[] RawBinary,
    int? FrameIntervalMs = null,
    byte[]? Guid = null);

public sealed record RazerOledContentUploadResult(
    RazerOledImageKind Kind,
    int UserSlot,
    int HardwareSlot,
    int Frames,
    int PacketCount,
    byte[] Guid,
    uint Checksum,
    byte? FramesPerSecond,
    bool PreviousContentRestored,
    bool PreviousContentUnknown,
    string? Warning = null);

/// <summary>
/// Device-side OLED image content operations. Implementations only expose this when
/// the original middleware bundle contains a verified flash upload path for the
/// connected identity.
/// </summary>
public interface IRazerOledContentService
{
    bool SupportsOledImageContent { get; }

    Task<RazerOledStoredImageInfo> ReadOledImageInfoAsync(
        RazerOledImageKind kind,
        int userSlot,
        CancellationToken cancellationToken = default);

    Task<RazerOledContentUploadResult> UploadOledContentAsync(
        RazerOledContentUploadRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

internal interface IRazerOledFlashTransport : IAsyncDisposable
{
    Task<byte[]?> ExchangeAsync(
        byte[] outputReport,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken);
}
