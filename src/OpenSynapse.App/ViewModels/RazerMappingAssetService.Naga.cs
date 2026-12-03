namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerMappingAssetService
{
    internal async Task<RazerMappingImageLayout?> GetNagaViewAsync(
        ushort productId, string viewId, CancellationToken cancellationToken = default)
    {
        var view = RazerNagaMappingViews.ForProduct(productId).FirstOrDefault(item => item.Id == viewId);
        if (view is null) return null;
        var assetProductId = OpenSynapse.Core.Devices.RazerProductAliases.Canonical(productId);
        var manifest = await ReadAssetManifestAsync(assetProductId, cancellationToken).ConfigureAwait(false);
        if (manifest is null || !manifest.MediaFiles.TryGetValue("static/media/" + view.ImageFile, out var image))
            return null;

        var path = await CacheRemoteFileAsync(assetProductId, image, MaxImageBytes, "image", cancellationToken)
            .ConfigureAwait(false);
        if (path is null) return null;
        var layout = await CreateImageOnlyAsync(new Uri(path), cancellationToken).ConfigureAwait(false);
        return layout is not null && Math.Abs(layout.SourceWidth / layout.SourceHeight -
            RazerNagaMappingViews.SourceWidth / RazerNagaMappingViews.SourceHeight) < 0.001
            ? layout : null;
    }
}
