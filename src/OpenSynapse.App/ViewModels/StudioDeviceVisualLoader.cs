using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Resolves the Chroma device manifest for one connected device and turns it
/// into canvas-ready paths. Artwork can be shared without changing the output PID.
/// </summary>
public sealed class StudioDeviceVisualLoader : IDisposable
{
    private readonly HttpClient _http;
    private readonly StudioManifestService _service;
    private readonly StudioProductImageService _images;

    public StudioDeviceVisualLoader(string? cacheDirectory = null)
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _service = new StudioManifestService(
            _http,
            cacheDirectory ?? AppDataPaths.Combine("lighting-studio", "manifests"),
            TimeSpan.FromMinutes(10),
            Path.Combine(AppContext.BaseDirectory, "Assets", "LightingLayouts", "studio-manifests.zip"));
        _images = new StudioProductImageService(
            _http,
            AppDataPaths.Combine("lighting-studio", "product-images"));
    }

    public Task<StudioDeviceVisual?> LoadAsync(DeviceDescriptor device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return LoadAsync(device.ProductId, device.Id, device.Name, cancellationToken);
    }

    public async Task<StudioDeviceVisual?> LoadAsync(
        ushort productId, string instanceId, string name, CancellationToken cancellationToken, int editionId = 0)
    {
        var manifest = await LoadManifestAsync(productId, editionId, cancellationToken).ConfigureAwait(false);
        return BuildVisual(manifest, productId, editionId, instanceId, name);
    }

    private async Task<StudioManifestDevice?> LoadManifestAsync(ushort productId, int editionId, CancellationToken token)
    {
        var owner = RazerProductEditions.ProductId(productId);
        var manifest = (await _service.GetAsync(owner, editionId, token).ConfigureAwait(false)).Manifest;
        if (manifest is null && editionId != 0)
            manifest = (await _service.GetAsync(owner, 0, token).ConfigureAwait(false)).Manifest;
        return manifest;
    }

    private StudioDeviceVisual? BuildVisual(StudioManifestDevice? manifest, ushort productId, int editionId,
        string instanceId, string name) => manifest is null ? null :
        StudioDeviceVisualBuilder.Build(manifest, instanceId, name, _service.TryReadSvgAsset) with
        {
            ProductId = productId,
            EditionId = editionId,
        };

    /// <summary>Builds the packaged layout immediately; the network fetch may replace it later.</summary>
    public StudioDeviceVisual? LoadOfflineVisual(ushort productId, string instanceId, string name, int editionId = 0)
    {
        if (productId == 0) return null;
        var owner = RazerProductEditions.ProductId(productId);
        var manifest = _service.TryGetOfflineCatalog(productId, editionId)?.Manifest;
        if (manifest is null && owner != productId) manifest = _service.TryGetOfflineCatalog(owner, editionId)?.Manifest;
        if (manifest is null && editionId != 0) return LoadOfflineVisual(productId, instanceId, name, 0);
        return BuildVisual(manifest, productId, editionId, instanceId, name);
    }

    /// <summary>Loads only the LED table; the device card does not need SVG paths.</summary>
    public async Task<StudioLedLayout?> LoadLayoutAsync(ushort productId, CancellationToken cancellationToken, int editionId = 0)
    {
        if (StudioLegacyLayoutCatalog.TryGet(productId, out var legacy)) return legacy;

        var manifest = await LoadManifestAsync(productId, editionId, cancellationToken).ConfigureAwait(false);
        if (manifest?.LedConfigJson is not { Length: > 0 } json)
        {
            return null;
        }

        try
        {
            return StudioLedLayout.Parse(json, manifest.EditionId);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or
            InvalidOperationException or JsonException)
        {
            return null;
        }
    }

    public async Task<StudioProductImage> LoadProductImageAsync(
        ushort productId,
        string? name,
        CancellationToken cancellationToken,
        int editionId = 0)
    {
        if (productId == 0) return StudioProductImage.Unavailable(name, "no-product");

        var owner = RazerProductEditions.ProductId(productId);
        if (await _images.GetCachedAsync(owner, name, cancellationToken, editionId).ConfigureAwait(false) is { } cached)
        {
            // The cached image is enough to paint the card; manifest revalidation can finish later.
            if (!RazerProductEditions.HasEditions(productId)) _ = RevalidateManifestAsync(owner, editionId);
            return cached;
        }

        // A number of non-Chroma mice have dashboard art but no lighting manifest.
        var coverProductId = RazerProductEditions.HasEditions(productId) ? owner :
            (await LoadManifestAsync(productId, editionId, cancellationToken).ConfigureAwait(false))?.CoverProductId ?? owner;
        return await _images.GetAsync(coverProductId, name, cancellationToken, editionId).ConfigureAwait(false);
    }

    private async Task RevalidateManifestAsync(ushort productId, int editionId)
    {
        try
        {
            await _service.GetAsync(productId, editionId, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // The image cache is independent of a background manifest refresh.
        }
    }

    public void Dispose() => _http.Dispose();
}
