using System.Collections.Concurrent;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Lighting;
using ImageKey = (ushort ProductId, int EditionId);

namespace OpenSynapse.App.ViewModels;

internal sealed class DeviceCardImages(DispatcherQueue dispatcher) : IDisposable
{
    private readonly Dictionary<ImageKey, ImageSource> _images = new();
    private readonly ConcurrentDictionary<ImageKey, bool> _pending = new();
    private IReadOnlyList<ConnectedDeviceRowViewModel> _rows = [];
    private StudioDeviceVisualLoader? _loader;

    internal void Update(IReadOnlyList<ConnectedDeviceRowViewModel> rows)
    {
        _rows = rows;
        var active = new HashSet<ImageKey>();
        foreach (var row in rows)
        {
            var key = row.ImageKey;
            if (key.ProductId == 0) continue;
            active.Add(key);
            if (_images.TryGetValue(key, out var image))
            {
                row.SetProductImage(image);
                continue;
            }

            // Base art can paint a card while a special edition is retried.
            if (key.EditionId != 0 && _images.TryGetValue((key.ProductId, 0), out var fallback))
            {
                active.Add((key.ProductId, 0));
                row.SetProductImage(fallback);
            }
            if (_pending.TryAdd(key, true)) _ = LoadAsync(key);
        }
        foreach (var key in _images.Keys)
            if (!active.Contains(key)) _images.Remove(key);
        MemoryTrace.DeviceImageCacheCount = _images.Count;
    }

    private async Task LoadAsync(ImageKey key)
    {
        var posted = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            _loader ??= new StudioDeviceVisualLoader();
            var image = await _loader.LoadProductImageAsync(key.ProductId, null, timeout.Token, key.EditionId)
                .ConfigureAwait(false);
            if (image.State != StudioProductImageState.Loaded || image.Path is not { } source) return;
            var path = await Task.Run(() => DeviceCardImage.EnsureCroppedAsync(source, timeout.Token), timeout.Token)
                .ConfigureAwait(false);
            posted = dispatcher.TryEnqueue(() =>
            {
                try { Publish(key, image.UsesBaseArtwork ? (key.ProductId, 0) : key, path); }
                finally { _pending.TryRemove(key, out _); }
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or HttpRequestException or
            InvalidOperationException or UriFormatException) { }
        finally
        {
            if (!posted) _pending.TryRemove(key, out _);
        }
    }

    private void Publish(ImageKey key, ImageKey artwork, string path)
    {
        // A receiver may have been re-paired before the dispatcher runs.
        foreach (var row in _rows)
        {
            if (row.ImageKey != key) continue;
            if (!_images.TryGetValue(artwork, out var image))
            {
                // Set the width before UriSource or the decoder ignores it.
                image = new BitmapImage { DecodePixelWidth = 256, UriSource = new Uri(path) };
                _images.Add(artwork, image);
                MemoryTrace.DeviceImageCacheCount = _images.Count;
            }
            if (!ReferenceEquals(row.ProductImage, image)) row.SetProductImage(image);
        }
    }

    public void Dispose()
    {
        _rows = [];
        _images.Clear();
        MemoryTrace.DeviceImageCacheCount = 0;
        _loader?.Dispose();
    }
}
