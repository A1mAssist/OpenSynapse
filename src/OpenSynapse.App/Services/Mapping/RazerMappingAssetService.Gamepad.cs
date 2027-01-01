using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

internal sealed record RazerGamepadMappingArtwork(Uri ImageUri, Uri? OverlayUri);

public sealed partial class RazerMappingAssetService
{
    internal async Task<RazerGamepadMappingArtwork?> GetGamepadArtworkAsync(
        ushort productId, CancellationToken cancellationToken = default)
    {
        productId = RazerProductAliases.Canonical(productId);
        if (RazerGamepadMappingLayouts.ForProduct(productId).Count == 0) return null;
        var manifest = await ReadAssetManifestAsync(productId, cancellationToken).ConfigureAwait(false);
        if (manifest is null) return null;
        var image = productId == 0x0A4C
            ? await SelectProductImageAsync(productId, manifest.Images3x, cancellationToken).ConfigureAwait(false)
            : manifest.Svg;
        if (image is null) return null;
        var imagePath = await CacheRemoteFileAsync(productId, image, MaxImageBytes, "image", cancellationToken).ConfigureAwait(false);
        if (imagePath is null) return null;
        var overlayKey = productId == 0x0A4C ? "static/media/Mkeys_0.svg" : "static/media/MKeys.svg";
        string? overlayPath = null;
        if (productId != 0x1013 && manifest.MediaFiles.TryGetValue(overlayKey, out var overlay))
            overlayPath = await CacheRemoteFileAsync(productId, overlay, MaxImageBytes, "image", cancellationToken).ConfigureAwait(false);
        return new(new Uri(imagePath), overlayPath is null ? null : new Uri(overlayPath));
    }
}
