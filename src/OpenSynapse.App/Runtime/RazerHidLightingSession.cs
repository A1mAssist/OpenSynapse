using System.Diagnostics;
using System.Globalization;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

/// <summary>Owns a single endpoint's software output, audio input and firmware hand-back.</summary>
internal sealed class RazerHidLightingSession : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1d / 60);
    private readonly RazerHidDeviceService _service;
    private readonly RazerHidSoftwareLightingRuntime? _runtime;
    private readonly Func<bool> _isCurrent;
    private readonly Func<bool>? _enabled;
    private readonly Func<bool>? _allowOverride;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private int _generation;
    private volatile bool _outputAllowed;
    private WasapiAudioMeterAdapter? _audio;
    private RazerHidLightingBaseline? _baseline;
    private bool _customActive;
    private int _disposed;
    internal RazerHidDeviceConnection Connection { get; }
    internal bool LightingEnabled { get; set; } = true;
    internal bool ChromaOverrideEnabled { get; set; } = true;
    internal bool IsRunning => _runtime?.IsRunning == true;
    private bool CanWrite => _disposed == 0 && !Connection.IsDisconnected && _isCurrent() &&
        LightingEnabled && (_enabled?.Invoke() ?? true) && !LightingHardwareControlPolicy.IsDisabled;

    internal RazerHidLightingSession(RazerHidDeviceService service, RazerHidDeviceConnection connection,
        Func<bool>? isCurrent = null, Func<bool>? enabled = null, Func<bool>? allowOverride = null,
        Action<string>? log = null)
    {
        _service = service;
        Connection = connection;
        _isCurrent = isCurrent ?? (() => !connection.IsDisconnected);
        _enabled = enabled;
        _allowOverride = allowOverride;
        _log = log;
        if (connection.Definition.MatrixDimensions is not null &&
            connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite))
            _runtime = new(service, () => [Connection], _ => _outputAllowed && CanWrite,
                _ => ChromaOverrideEnabled && (_allowOverride?.Invoke() ?? true), connection.InstanceId,
                diagnostic: log);
    }

    internal void Rearm() => _runtime?.InvalidateOutputState();

    internal async Task StartAsync(LightingProfile profile, CancellationToken token)
    {
        // Copy before waiting. No frame provider or continuation retains an editor.
        var effect = Enum.Parse<RazerHidLightingEffect>(profile.Effect, true);
        var generation = Interlocked.Increment(ref _generation);
        bool Current() => generation == Volatile.Read(ref _generation) && CanWrite && !token.IsCancellationRequested;
        byte Number(string key, byte fallback) => profile.Parameters.TryGetValue(key, out var raw) &&
            byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        var zone = (RazerHidLedZone)Number("zone", (byte)Connection.Definition.DefaultLedZone);
        var brightness = RazerHidLightingProtocol.UsesSoftwareBrightness(Connection.Definition.ProductId) ||
            Connection.LightingZones.GetValueOrDefault(zone) is { CanWriteBrightness: false } ? Number("brightness", 255) : (byte)255;
        var speed = Number("speed", 2);
        var direction = Number("direction", 1);
        var width = profile.Parameters.TryGetValue("width", out var rawWidth) &&
            double.TryParse(rawWidth, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedWidth) ? parsedWidth : 300;
        RazerRgb Color(string key, string fallback)
        {
            var color = StudioRgb.FromHex(profile.Parameters.GetValueOrDefault(key) ?? fallback);
            return new((byte)(color.R * brightness / 255), (byte)(color.G * brightness / 255),
                (byte)(color.B * brightness / 255));
        }
        var palette = LightingPalette.Create(Color("color", "00FF66"), Color("color2", "0099FF"), Color("color3", "FF2040"));
        var animationName = profile.Parameters.GetValueOrDefault("chromaAnimation");
        await _gate.WaitAsync(token);
        try
        {
            if (_runtime is null || !Current()) return;
            _outputAllowed = false;
            await StopCoreAsync(restore: false, token);
            if (!_customActive)
            {
                _baseline = await RazerHidLightingBaseline.CaptureAsync(_service, Connection, token);
                _customActive = true;
            }
            if (!Current()) return;
            await _service.SetCustomFrameEffectAsync(Connection, token);
            if (!Current()) return;
            if (effect == RazerHidLightingEffect.SoftwareAudioMeter)
            {
                _audio = new WasapiAudioMeterAdapter();
                await _audio.StartAsync(token);
            }
            ChromaFileFrameSource? chroma = null;
            if (effect == RazerHidLightingEffect.SoftwareChromaFile)
            {
                if (string.IsNullOrWhiteSpace(animationName) || !ChromaFileAnimationStore.TryLoad(animationName, out var animation) || animation is null)
                    throw new InvalidOperationException("Import a .chroma animation before applying this effect.");
                chroma = new(animation, useSourceFrames: true);
            }
            if (!Current()) return;
            var matrix = Connection.Definition.MatrixDimensions!;
            var elapsed = TimeSpan.Zero;
            var timestamp = Stopwatch.GetTimestamp();
            double audioLevel = 0;
            _outputAllowed = true;
            await _runtime.StartOrReplaceAsync(ct =>
            {
                var now = Stopwatch.GetTimestamp();
                var delta = Stopwatch.GetElapsedTime(timestamp, now);
                timestamp = now;
                elapsed += delta;
                if (chroma is not null) return chroma.RenderAsync(elapsed, ct);
                var frame = effect switch
                {
                    RazerHidLightingEffect.SoftwareSpectrum => QuickLightingEngine.RenderSpectrum(elapsed, matrix.Rows, matrix.Columns, palette),
                    RazerHidLightingEffect.SoftwareFire => QuickLightingEngine.RenderFire(elapsed, 710, matrix.Rows, matrix.Columns, palette),
                    RazerHidLightingEffect.SoftwareWheel => QuickLightingEngine.RenderWheel(elapsed, direction == 1
                        ? QuickLightingDirection.Clockwise : QuickLightingDirection.CounterClockwise, matrix.Rows, matrix.Columns, palette, speed),
                    RazerHidLightingEffect.SoftwareAudioMeter => AudioFrame(),
                    _ => RenderStudioFrame(effect, palette, matrix.Rows, matrix.Columns, speed, direction, width, elapsed),
                };
                return ValueTask.FromResult<IReadOnlyList<RazerRgb>>(frame);
                IReadOnlyList<RazerRgb> AudioFrame()
                {
                    var level = _audio?.ReadLevel() ?? 0;
                    audioLevel = elapsed <= Interval ? level : QuickLightingEngine.SmoothAudioLevel(audioLevel, level, delta);
                    return QuickLightingEngine.RenderAudioMeter(audioLevel, 0, matrix.Rows, matrix.Columns, palette);
                }
            }, chroma?.Rows ?? matrix.Rows, chroma?.Columns ?? matrix.Columns, Interval, _lifetime.Token);
        }
        finally { _gate.Release(); }
    }

    private static IReadOnlyList<RazerRgb> RenderStudioFrame(RazerHidLightingEffect effect, LightingPalette palette,
        int rows, int columns, byte speed, byte direction, double width, TimeSpan elapsed)
    {
        var kind = effect switch
        {
            RazerHidLightingEffect.SoftwareWave => StudioEffectKind.Wave,
            RazerHidLightingEffect.SoftwareGradient => StudioEffectKind.Gradient,
            RazerHidLightingEffect.SoftwareRipple => StudioEffectKind.Ripple,
            RazerHidLightingEffect.SoftwareTidal => StudioEffectKind.Tidal,
            RazerHidLightingEffect.SoftwareRadiate => StudioEffectKind.Radiate,
            _ => throw new InvalidOperationException("Unsupported software lighting effect."),
        };
        var parameters = StudioEffectCatalog.CreateDefault(kind);
        parameters.ColorStops.Clear();
        for (var i = 0; i < palette.Colors.Count; i++)
        {
            var color = palette.Colors[i];
            var stop = palette.Colors.Count == 1 ? 0 : (int)Math.Round(i * 100d / (palette.Colors.Count - 1), MidpointRounding.AwayFromZero);
            parameters.ColorStops.Add(new(stop, new(color.Red, color.Green, color.Blue)));
        }
        var first = palette.Colors[0];
        var last = palette.Colors[^1];
        parameters.Primary = new(first.Red, first.Green, first.Blue);
        parameters.Secondary = new(last.Red, last.Green, last.Blue);
        parameters.Width = width;
        parameters.Speed = speed switch { 1 => 10, 2 => 30, _ => 50 };
        if (kind == StudioEffectKind.Wave) parameters.Angle = direction == 1 ? 90 : 270;
        if (kind == StudioEffectKind.Ripple) parameters.PlaybackStart = StudioPlaybackStart.Random;
        var cycle = StudioEffectRenderer.CycleSeconds(parameters, rows, columns);
        return StudioEffectRenderer.Render(parameters, rows, columns, cycle > 0 ? elapsed.TotalSeconds % cycle : elapsed.TotalSeconds)
            .Select(color => new RazerRgb(color.R, color.G, color.B)).ToArray();
    }

    internal async Task StopAsync(CancellationToken token, bool restore = true)
    {
        _outputAllowed = false;
        Interlocked.Increment(ref _generation);
        await _gate.WaitAsync();
        try { await StopCoreAsync(restore, CancellationToken.None); }
        finally { _gate.Release(); }
    }

    private async Task StopCoreAsync(bool restore, CancellationToken token)
    {
        if (_runtime is not null) await _runtime.StopAsync(token).ConfigureAwait(false);
        if (_audio is { } audio) { await audio.DisposeAsync().ConfigureAwait(false); _audio = null; }
        if (!restore || !_customActive) return;
        if (Connection.IsDisconnected || !_isCurrent()) { _baseline = null; _customActive = false; return; }
        // Clear only after a successful hand-back; transient failures remain retryable.
        if (_baseline is { } baseline)
        {
            var failures = await baseline.RestoreAsync(_service, Connection, token).ConfigureAwait(false);
            if (failures.Count != 0) throw new AggregateException("Software lighting hand-back failed.", failures);
        }
        else if (!await RazerHidLightingBaseline.ApplyExitEffectAsync(_service, Connection, token).ConfigureAwait(false))
        {
            _log?.Invoke($"{Connection.InstanceId}: no lighting effect can replace the last software frame.");
            return;
        }
        _baseline = null;
        _customActive = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        try { await StopAsync(CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            if (_runtime is not null) await _runtime.DisposeAsync().ConfigureAwait(false);
            _lifetime.Dispose();
        }
    }
}
