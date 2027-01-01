using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed partial class StudioPlaybackSession
{
    private readonly Dictionary<StudioEffectParams, string?> _loadedMedia = new(ReferenceEqualityComparer.Instance);
    private const int MediaLoadCacheLimit = 128;
    private readonly Dictionary<StudioEffectParams, MediaLoad> _mediaLoads =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<StudioEffectParams, (string? Source, long Ticks)> _loadedChroma =
        new(ReferenceEqualityComparer.Instance);

    private sealed class MediaLoad(string? source, CancellationTokenSource cancellation)
    {
        public string? Source { get; } = source;
        public CancellationTokenSource Cancellation { get; } = cancellation;
    }

    private IEnumerable<StudioProfile?> MediaProfiles() { yield return OutputSnapshot; }

    /// <summary>
    /// Starts every Generate layer/region load independently. The UI keeps its
    /// procedural fallback until the first frame arrives; the remaining video
    /// frames are filled by <see cref="StudioVideoPlayback"/>'s worker.
    /// </summary>
    private Task EnsureMediaSamplerAsync()
    {
        if (_disposed != 0) return Task.CompletedTask;
        EnsureChromaSamplers();

        var current = MediaProfiles().SelectMany(StudioMediaPreload.EnumerateGenerateParams).ToArray();
        var currentSet = new HashSet<StudioEffectParams>(current, ReferenceEqualityComparer.Instance);

        // Completed decoders have left _mediaLoads, but their markers still own the params and frames.
        foreach (var parameters in _loadedMedia.Keys.Where(key => !currentSet.Contains(key)).ToArray())
            _loadedMedia.Remove(parameters);

        foreach (var pair in _mediaLoads.ToArray())
        {
            if (currentSet.Contains(pair.Key) &&
                string.Equals(pair.Key.MediaSrc, pair.Value.Source, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CancelMediaLoad(pair.Key, pair.Value);
        }

        foreach (var parameters in current)
        {
            var source = parameters.MediaSrc;
            if (_loadedMedia.TryGetValue(parameters, out var loaded) &&
                string.Equals(source, loaded, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (_loadedMedia.Count >= MediaLoadCacheLimit) CancelMediaLoads();
            _loadedMedia[parameters] = source;
            var load = new MediaLoad(source, new CancellationTokenSource());
            _mediaLoads[parameters] = load;
            _ = LoadMediaAsync(parameters, load);
        }

        return Task.CompletedTask;
    }

    private async Task LoadMediaAsync(StudioEffectParams parameters, MediaLoad load)
    {
        var cancellationToken = load.Cancellation.Token;
        try
        {
            var sampler = await StudioMediaSource.TryLoadProgressiveAsync(load.Source, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _disposed != 0) return;
            if (!_mediaLoads.TryGetValue(parameters, out var current) ||
                !ReferenceEquals(current, load))
            {
                return;
            }

            parameters.MediaSampler = sampler;
            NotifyChanged();
            if (string.IsNullOrWhiteSpace(load.Source)) return;

            if (sampler is null)
            {
                ForgetMediaLoad(parameters, load);
                ReportMediaFallback(load.Source, unavailable: true, detail: null);
                return;
            }

            var warning = sampler.DecodeWarning;
            if (!string.IsNullOrWhiteSpace(warning))
            {
                ReportMediaFallback(load.Source, unavailable: false, warning);
            }

            // Keep the load record alive until the background cache stops so a
            // later source change can still cancel it after the first frame.
            await sampler.BackgroundLoad;
            if (!cancellationToken.IsCancellationRequested && _disposed == 0 &&
                !string.Equals(sampler.DecodeWarning, warning, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(sampler.DecodeWarning))
            {
                ReportMediaFallback(load.Source, unavailable: false, sampler.DecodeWarning);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A new project or source replaced this load.
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested && _disposed == 0)
            {
                if (!string.IsNullOrWhiteSpace(load.Source)) ForgetMediaLoad(parameters, load);
                ReportMediaFallback(load.Source, unavailable: true, exception.Message);
            }
        }
        finally
        {
            if (_mediaLoads.TryGetValue(parameters, out var current) &&
                ReferenceEquals(current, load))
            {
                _mediaLoads.Remove(parameters);
            }

            load.Cancellation.Dispose();
        }
    }

    /// <summary>Puts a failed or degraded media load on the page status line.</summary>
    private void ReportMediaFallback(string? source, bool unavailable, string? detail)
    {
        if (string.IsNullOrWhiteSpace(source)) return;

        var file = Path.GetFileName(source);
        var reason = string.IsNullOrWhiteSpace(detail)
            ? AppStrings.Text("LightingStudioMediaUnavailableReason")
            : detail.Trim();
        var message = AppStrings.FormatText(
            unavailable ? "LightingStudioStatusMediaUnavailable" : "LightingStudioStatusMediaDecodeFallback",
            file,
            reason);

        void Report() => StatusText = message;
        // Queue even on the UI thread so the project-load status message that
        // follows ApplyProject cannot overwrite the media warning.
        if (_dispatcher is { } dispatcher) dispatcher.TryEnqueue(Report);
        else Report();
    }

    /// <summary>Clears the cache marker so a failed source can be retried later.</summary>
    private void ForgetMediaLoad(StudioEffectParams parameters, MediaLoad load)
    {
        if (_mediaLoads.TryGetValue(parameters, out var current) &&
            ReferenceEquals(current, load))
        {
            _loadedMedia.Remove(parameters);
        }
    }

    private void CancelMediaLoad(StudioEffectParams parameters, MediaLoad load)
    {
        if (_mediaLoads.TryGetValue(parameters, out var current) &&
            ReferenceEquals(current, load))
        {
            _mediaLoads.Remove(parameters);
        }

        _loadedMedia.Remove(parameters);
        try
        {
            load.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The worker already completed.
        }
    }

    /// <summary>Stops queued/active media loads when the project or view model closes.</summary>
    private void CancelMediaLoads()
    {
        foreach (var pair in _mediaLoads.ToArray()) CancelMediaLoad(pair.Key, pair.Value);
        _loadedMedia.Clear();
        _loadedChroma.Clear();
    }

    /// <summary>
    /// Parses each .chroma layer once per source. Parsing is bounded to 5 MiB and
    /// a flat frame loop, so it runs on the UI thread and marks the document dirty
    /// for the preview once the sampler is attached.
    /// </summary>
    private void EnsureChromaSamplers()
    {
        if (_disposed != 0) return;
        var current = MediaProfiles().SelectMany(StudioMediaPreload.EnumerateChromaFileParams).ToArray();
        var live = new HashSet<StudioEffectParams>(current, ReferenceEqualityComparer.Instance);
        foreach (var parameters in _loadedChroma.Keys.Where(key => !live.Contains(key)).ToArray())
        {
            _loadedChroma.Remove(parameters);
        }

        var changed = false;
        foreach (var parameters in current)
        {
            var stamp = ChromaStamp(parameters.MediaSrc);
            if (_loadedChroma.TryGetValue(parameters, out var loaded) &&
                loaded == stamp)
            {
                continue;
            }

            _loadedChroma[parameters] = stamp;
            parameters.ChromaSampler = TryLoadChromaSampler(parameters.MediaSrc, out var error);
            changed = true;
            if (error is not null) ReportChromaFallback(parameters.MediaSrc, error);
        }

        if (changed) NotifyChanged();
    }

    private static (string? Source, long Ticks) ChromaStamp(string? path) =>
        (path, string.IsNullOrWhiteSpace(path) || !File.Exists(path)
            ? 0
            : File.GetLastWriteTimeUtc(path).Ticks);

    private static IStudioChromaSampler? TryLoadChromaSampler(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return new StudioChromaFileSampler(ChromaFileAnimationParser.ParseFile(path));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or
            UnauthorizedAccessException or NotSupportedException)
        {
            error = exception.Message;
            return null;
        }
    }

    private void ReportChromaFallback(string? source, string detail)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        var message = AppStrings.FormatText(
            "LightingStudioStatusChromaUnavailable",
            Path.GetFileName(source),
            detail.Trim());
        void Report() => StatusText = message;
        if (_dispatcher is { } dispatcher) dispatcher.TryEnqueue(Report);
        else Report();
    }

    private static StudioInputSources RequiredInputSources(StudioProfile? profile)
    {
        var sources = StudioInputSources.None;
        if (profile is null) return sources;
        foreach (var layer in profile.EnumerateLayers())
        {
            if (layer.IsGroup || !layer.Visible || layer.Opacity <= 0) continue;
            if (layer.Regions.Count == 0) sources |= StudioInputSampler.RequiredSources(layer.Params);
            foreach (var region in layer.Regions)
                if (region.Devices.Count != 0) sources |= StudioInputSampler.RequiredSources(region.Params);
        }
        return sources;
    }


    private readonly Dictionary<Guid, StudioInputSources> _previewInputs = new();
    private Task? _inputStop;
    internal Task SetPreviewSourcesAsync(Guid owner, StudioInputSources sources)
    {
        if (sources == StudioInputSources.None) _previewInputs.Remove(owner);
        else _previewInputs[owner] = sources;
        return EnsureInputAsync();
    }
    private Task EnsureInputAsync()
    {
        if (_inputSampler is null || _disposed != 0) return Task.CompletedTask;
        var sources = StudioInputSources.None;
        if (!RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true)
        {
            if (_applyingOutput || IsApplied && HasAvailableOutput(_activeScope)) sources |= RequiredInputSources(OutputSnapshot);
            if (_profileLighting is null) foreach (var preview in _previewInputs.Values) sources |= preview;
        }
        if (sources != StudioInputSources.None)
        {
            _inputStop = null;
            return _inputSampler.StartAsync(sources, CancellationToken.None).AsTask();
        }
        if (_inputStop is { IsFaulted: false, IsCanceled: false }) return _inputStop;
        return _inputStop = _inputSampler.StopAsync().AsTask();
    }
}
