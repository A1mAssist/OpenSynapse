using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

[Flags]
internal enum StudioInputSources
{
    None = 0,
    Audio = 1,
    Screen = 2,
    System = 4,
    All = Audio | Screen | System,
}

/// <summary>
/// Samples the display and system audio once per studio frame and exposes the
/// result as <see cref="StudioEffectInput"/>.
/// </summary>
internal sealed class StudioInputSampler : ILightingInputAdapter
{
    private const int FramePollMilliseconds = 16;
    private readonly WindowsDisplayCaptureAdapter _display;
    private readonly WasapiAudioMeterAdapter _audio;
    private readonly Func<StudioSystemInput> _system;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _audioGate = new();
    private CancellationTokenSource? _stop;
    private CancellationTokenSource? _screenStop;
    private Task? _framePump;
    private AmbientCaptureFrame? _latestFrame;
    private bool _started;
    private bool _audioStarted;
    private int _sources = (int)StudioInputSources.All;
    private long _lastAudioTimestamp;
    private double _audioLevel;
    private int _disposed;

    internal StudioInputSampler()
        : this(new WindowsDisplayCaptureAdapter(), new WasapiAudioMeterAdapter())
    {
    }

    internal StudioInputSampler(
        WindowsDisplayCaptureAdapter display,
        WasapiAudioMeterAdapter audio,
        Func<StudioSystemInput>? system = null)
    {
        _display = display ?? throw new ArgumentNullException(nameof(display));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _system = system ?? new StudioSystemSampler().Sample;
    }

    /// <summary>The last level produced by <see cref="Sample"/>; silent input is zero.</summary>
    public double AudioLevel => Volatile.Read(ref _audioLevel);

    /// <summary>True once the display capture has produced at least one frame.</summary>
    internal bool HasScreenFrame => Volatile.Read(ref _latestFrame) is not null;

    internal static StudioInputSources RequiredSources(StudioEffectParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.Effect == StudioEffectKind.Audio) return StudioInputSources.Audio;
        if (parameters.Effect == StudioEffectKind.Ambient) return StudioInputSources.Screen;
        if (parameters.Effect != StudioEffectKind.Preset) return StudioInputSources.None;
        var preset = parameters.PresetDefinition ?? StudioPresetCatalog.Default.Find(parameters.Preset);
        var sources = StudioInputSources.None;
        if (preset is null) return sources;
        foreach (var layer in preset.Layers)
        {
            if (layer.ModuleId.StartsWith("music.", StringComparison.Ordinal)) sources |= StudioInputSources.Audio;
            if (layer.ModuleId.StartsWith("screen.", StringComparison.Ordinal)) sources |= StudioInputSources.Screen;
            if (layer.ModuleId.StartsWith("system.", StringComparison.Ordinal)) sources |= StudioInputSources.System;
        }
        return sources;
    }

    public ValueTask StartAsync(CancellationToken cancellationToken) =>
        StartAsync(StudioInputSources.All, cancellationToken);

    /// <summary>Updates the requested sources without restarting capture shared by both selections.</summary>
    public async ValueTask StartAsync(StudioInputSources sources, CancellationToken cancellationToken)
    {
        if ((sources & ~StudioInputSources.All) != 0) throw new ArgumentOutOfRangeException(nameof(sources));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_stop is { IsCancellationRequested: true }) await StopCoreAsync().ConfigureAwait(false);
            var previous = Volatile.Read(ref _started)
                ? (StudioInputSources)Volatile.Read(ref _sources) : StudioInputSources.None;
            var stop = _stop ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Volatile.Write(ref _started, true);

            if (_screenStop is not null && (!sources.HasFlag(StudioInputSources.Screen) || _framePump is { IsCompleted: true }))
            {
                await StopScreenAsync().ConfigureAwait(false);
                previous &= ~StudioInputSources.Screen;
            }
            if (previous.HasFlag(StudioInputSources.Audio) && !sources.HasFlag(StudioInputSources.Audio))
            {
                await StopAudioAsync().ConfigureAwait(false);
                previous &= ~StudioInputSources.Audio;
            }
            Volatile.Write(ref _sources, (int)previous);
            if (sources.HasFlag(StudioInputSources.Audio) && !previous.HasFlag(StudioInputSources.Audio))
            {
                try
                {
                    await _audio.StartAsync(stop.Token).ConfigureAwait(false);
                    Volatile.Write(ref _audioStarted, true);
                }
                catch (Exception exception) when (IsAudioUnavailable(exception))
                {
                    // Optional audio must not prevent screen or system effects starting.
                }
                Volatile.Write(ref _sources, (int)(previous | StudioInputSources.Audio));
            }
            if (sources.HasFlag(StudioInputSources.Screen) && _screenStop is null)
            {
                var screen = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                try { await _display.StartAsync(screen.Token).ConfigureAwait(false); }
                catch { screen.Dispose(); throw; }
                _screenStop = screen;
                _framePump = Task.Run(() => PumpFramesAsync(screen.Token), CancellationToken.None);
            }
            Volatile.Write(ref _sources, (int)sources);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask StopAsync()
    {
        // Cancel before waiting for an in-flight source change.
        try
        {
            Volatile.Read(ref _stop)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A concurrent stop already completed.
        }

        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// Takes one screen and audio snapshot for a matrix. The returned sampler
    /// indexes the snapshot; it never touches the capture adapters.
    /// </summary>
    public StudioEffectInput Sample(int rows, int columns) => Sample(rows, columns, StudioInputSources.All);

    internal StudioEffectInput Sample(int rows, int columns, StudioInputSources sources)
    {
        ValidateTarget(rows, columns);
        var screen = sources.HasFlag(StudioInputSources.Screen);
        var frame = screen ? Volatile.Read(ref _latestFrame) : null;
        var pixels = frame is null ? null : CreateSnapshot(frame, rows, columns);
        var (level, audio) = sources.HasFlag(StudioInputSources.Audio) ? ReadAudio() : default;
        return new StudioEffectInput(
            level,
            !screen ? null : pixels is null ? static (_, _) => StudioRgb.Black : (column, row) => pixels[row * columns + column],
            !screen ? null : pixels is null ? static (_, _) => StudioRgb.Black : (u, v) => SampleUv(pixels, rows, columns, u, v),
            screen ? _display.CaptureRegion : null,
            Audio: audio,
            System: (sources & (StudioInputSources)Volatile.Read(ref _sources) & StudioInputSources.System) != 0
                ? _system() : null);
    }

    internal void SetCaptureRegion(StudioScreenRect region) => _display.SetCaptureRegion(region);

    /// <summary>
    /// Bilinearly samples a matrix snapshot at a normalized 0..1 position.
    /// The snapshot array is never mutated, so concurrent reads are safe.
    /// </summary>
    internal static StudioRgb SampleUv(
        StudioRgb[] pixels,
        int rows,
        int columns,
        double u,
        double v)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ValidateTarget(rows, columns);
        if (pixels.Length != rows * columns)
        {
            throw new ArgumentException(
                "The matrix dimensions do not match its pixel count.",
                nameof(pixels));
        }

        var sourceX = ClampUnit(u) * columns - 0.5;
        var sourceY = ClampUnit(v) * rows - 0.5;
        var x0 = (int)Math.Floor(sourceX);
        var y0 = (int)Math.Floor(sourceY);
        var fx = sourceX - x0;
        var fy = sourceY - y0;
        var x1 = Math.Clamp(x0 + 1, 0, columns - 1);
        var y1 = Math.Clamp(y0 + 1, 0, rows - 1);
        x0 = Math.Clamp(x0, 0, columns - 1);
        y0 = Math.Clamp(y0, 0, rows - 1);

        var topLeft = pixels[y0 * columns + x0];
        var topRight = pixels[y0 * columns + x1];
        var bottomLeft = pixels[y1 * columns + x0];
        var bottomRight = pixels[y1 * columns + x1];
        return new StudioRgb(
            Blend(topLeft.R, topRight.R, bottomLeft.R, bottomRight.R, fx, fy),
            Blend(topLeft.G, topRight.G, bottomLeft.G, bottomRight.G, fx, fy),
            Blend(topLeft.B, topRight.B, bottomLeft.B, bottomRight.B, fx, fy));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await StopAsync().ConfigureAwait(false);
            await _display.DisposeAsync().ConfigureAwait(false);
            try
            {
                await _audio.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsAudioUnavailable(exception)) { }
        }
    }

    internal static StudioRgb[] CreateSnapshot(AmbientCaptureFrame? frame, int rows, int columns)
    {
        ValidateTarget(rows, columns);
        return frame is null
            ? new StudioRgb[rows * columns]
            : ResizeFrame(frame.ScreenPixels, frame.ScreenWidth, frame.ScreenHeight, rows, columns);
    }

    internal static StudioRgb[] ResizeFrame(
        IReadOnlyList<RazerRgb> pixels,
        int width,
        int height,
        int rows,
        int columns)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ValidateTarget(rows, columns);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (pixels.Count != checked(width * height))
        {
            throw new ArgumentException("The frame dimensions do not match its pixel count.", nameof(pixels));
        }

        var result = new StudioRgb[rows * columns];
        for (var row = 0; row < rows; row++)
        {
            var sourceY = (row + 0.5) * height / rows - 0.5;
            var y0 = (int)Math.Floor(sourceY);
            var fy = sourceY - y0;
            var y1 = Math.Clamp(y0 + 1, 0, height - 1);
            y0 = Math.Clamp(y0, 0, height - 1);
            for (var column = 0; column < columns; column++)
            {
                var sourceX = (column + 0.5) * width / columns - 0.5;
                var x0 = (int)Math.Floor(sourceX);
                var fx = sourceX - x0;
                var x1 = Math.Clamp(x0 + 1, 0, width - 1);
                x0 = Math.Clamp(x0, 0, width - 1);

                var topLeft = pixels[y0 * width + x0];
                var topRight = pixels[y0 * width + x1];
                var bottomLeft = pixels[y1 * width + x0];
                var bottomRight = pixels[y1 * width + x1];
                result[row * columns + column] = new StudioRgb(
                    Blend(topLeft.Red, topRight.Red, bottomLeft.Red, bottomRight.Red, fx, fy),
                    Blend(topLeft.Green, topRight.Green, bottomLeft.Green, bottomRight.Green, fx, fy),
                    Blend(topLeft.Blue, topRight.Blue, bottomLeft.Blue, bottomRight.Blue, fx, fy));
            }
        }

        return result;
    }

    internal static double SmoothLevel(double previous, double current, TimeSpan elapsed) =>
        QuickLightingEngine.SmoothAudioLevel(
            WasapiAudioMeterAdapter.NormalizeLevel(previous),
            WasapiAudioMeterAdapter.NormalizeLevel(current),
            elapsed);

    private async Task PumpFramesAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await _display.ReadFrameAsync(cancellationToken).ConfigureAwait(false);
                if (!ReferenceEquals(frame, Volatile.Read(ref _latestFrame)))
                {
                    Volatile.Write(ref _latestFrame, frame);
                    continue;
                }

                await Task.Delay(FramePollMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            // Screen capture is optional and must not fail the lighting loop.
            Volatile.Write(ref _latestFrame, null);
        }
    }

    private (double Level, StudioAudioFrame Frame) ReadAudio()
    {
        lock (_audioGate)
        {
            if (!Volatile.Read(ref _started) || !Volatile.Read(ref _audioStarted))
            {
                return (0, StudioAudioFrame.Silence);
            }

            StudioAudioFrame frame;
            try
            {
                frame = _audio.ReadSample();
            }
            catch (InvalidOperationException)
            {
                return (0, StudioAudioFrame.Silence);
            }

            var now = Stopwatch.GetTimestamp();
            var elapsed = _lastAudioTimestamp == 0
                ? TimeSpan.Zero
                : Stopwatch.GetElapsedTime(_lastAudioTimestamp, now);
            _lastAudioTimestamp = now;
            var level = SmoothLevel(_audioLevel, frame.Peak, elapsed);
            Volatile.Write(ref _audioLevel, level);
            return (level, frame);
        }
    }

    private async Task StopCoreAsync()
    {
        var stop = _stop;
        _stop = null;
        Volatile.Write(ref _started, false);
        Volatile.Write(ref _sources, (int)StudioInputSources.None);
        stop?.Cancel();
        try { await StopScreenAsync().ConfigureAwait(false); }
        finally
        {
            stop?.Dispose();
            await StopAudioAsync().ConfigureAwait(false);
        }
    }

    private async Task StopAudioAsync()
    {
        Volatile.Write(ref _audioStarted, false);
        lock (_audioGate)
        {
            _lastAudioTimestamp = 0;
            Volatile.Write(ref _audioLevel, 0);
        }
        try { await _audio.StopAsync().ConfigureAwait(false); }
        catch (Exception exception) when (IsAudioUnavailable(exception)) { }
    }

    private async Task StopScreenAsync()
    {
        if (_screenStop is not { } stop) return;
        _screenStop = null;
        var pump = _framePump;
        _framePump = null;
        stop.Cancel();
        try
        {
            if (pump is not null) await pump.ConfigureAwait(false);
            Volatile.Write(ref _latestFrame, null);
            try
            {
                await _display.StopAsync().ConfigureAwait(false);
            }
            catch (AmbientCaptureException)
            {
            }

        }
        finally
        {
            stop.Dispose();
        }
    }

    private static bool IsAudioUnavailable(Exception exception) =>
        exception is COMException or NotSupportedException;

    private static void ValidateTarget(int rows, int columns)
    {
        if (rows <= 0) throw new ArgumentOutOfRangeException(nameof(rows));
        if (columns <= 0) throw new ArgumentOutOfRangeException(nameof(columns));
        if ((long)rows * columns > StudioCompositor.MaxPixels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(columns),
                "The matrix is larger than the supported canvas.");
        }
    }

    private static double ClampUnit(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static byte Blend(
        byte topLeft,
        byte topRight,
        byte bottomLeft,
        byte bottomRight,
        double x,
        double y)
    {
        var top = topLeft + (topRight - topLeft) * x;
        var bottom = bottomLeft + (bottomRight - bottomLeft) * x;
        return (byte)Math.Clamp(Math.Round(top + (bottom - top) * y), 0, 255);
    }
}
