using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerMappingAssetService
{
    /// <summary>
    /// When the edition cannot select a render, use the plainest valid image:
    /// fewest saturated pixels, then the darkest.
    /// </summary>
    private async Task<string?> SelectProductImageAsync(
        ushort productId,
        IReadOnlyList<string> candidates,
        CancellationToken cancellationToken,
        string? preferredImage = null)
    {
        string? chosen = null;
        var chosenSaturated = double.MaxValue;
        var chosenBrightness = double.MaxValue;
        var images = preferredImage is null ? candidates : new[] { preferredImage }.Concat(candidates);
        foreach (var candidate in images.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = await CacheRemoteFileAsync(
                productId, candidate, MaxImageBytes, "image", cancellationToken).ConfigureAwait(false);
            if (path is null) continue;

            try
            {
                if (!path.EndsWith(".avif", StringComparison.OrdinalIgnoreCase))
                {
                    if (await CreateImageOnlyAsync(new Uri(path), cancellationToken).ConfigureAwait(false) is not null)
                        return chosen ?? candidate;
                    TryDelete(path);
                    continue;
                }

                if (!RazerAvifDecoder.TryDecode(
                        await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false),
                        out var pixels, out _, out _))
                {
                    TryDelete(path);
                    continue;
                }

                if (candidate == preferredImage) return candidate;

                var (saturated, brightness) = ScoreProductImage(pixels);
                if (saturated < chosenSaturated - 0.005 ||
                    (Math.Abs(saturated - chosenSaturated) <= 0.005 && brightness < chosenBrightness))
                {
                    chosen = candidate;
                    chosenSaturated = saturated;
                    chosenBrightness = brightness;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.TryWrite("mapping-catalog", $"pid={productId:X4} image unavailable: {exception.Message}");
            }
        }

        Log.TryWrite(
            "mapping-catalog",
            $"pid={productId:X4} art candidates={candidates.Count} chosen={Path.GetFileName(chosen)}");

        return chosen;
    }

    private async Task<string?> LoadEditionImageAsync(
        ushort productId,
        int editionId,
        RazerMappingBundle bundle,
        AssetManifest manifest,
        CancellationToken cancellationToken)
    {
        foreach (var edition in new[] { editionId, 0 }.Distinct())
        {
            if (bundle.EditionImages.TryGetValue(edition, out var image)) return image;
            if (!bundle.EditionImageChunks.TryGetValue(edition, out var module) ||
                !manifest.ScriptChunks.TryGetValue(module.ChunkId, out var script)) continue;

            var path = await CacheRemoteFileAsync(productId, script, MaxScriptBytes, "script", cancellationToken)
                .ConfigureAwait(false);
            if (path is null) continue;

            var source = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (RazerMappingBundleParser.FindImageModule(source, module.ModuleId) is { } chunkImage)
                return chunkImage;
        }

        return null;
    }

    private static (double Saturated, double Brightness) ScoreProductImage(byte[] bgra)
    {
        long saturated = 0;
        long opaque = 0;
        long brightness = 0;
        for (var offset = 0; offset + 3 < bgra.Length; offset += 4)
        {
            if (bgra[offset + 3] < 16)
            {
                continue;
            }

            var blue = bgra[offset];
            var green = bgra[offset + 1];
            var red = bgra[offset + 2];
            var max = Math.Max(red, Math.Max(green, blue));
            var min = Math.Min(red, Math.Min(green, blue));
            if (max - min > 60)
            {
                saturated++;
            }

            brightness += max;
            opaque++;
        }

        return opaque == 0 ? (1, 255) : ((double)saturated / opaque, (double)brightness / opaque);
    }
}
