using System.Diagnostics;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.Windows.Lighting;

// Owns streaming resources independently of any device-page editor.
internal sealed class HeadsetLightingRuntime(RazerHeadsetAudioConnection connection, Action<string>? diagnostic,
    Func<IHeadsetFrameOutput>? openOutput = null) : IAsyncDisposable
{
    private readonly RazerHeadsetAudioConnection _connection = connection;
    private readonly Action<string>? _diagnostic = diagnostic;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private bool IsNariUltimate => _connection.ProductId == 0x051A;
    internal bool HasPump => _softwarePump is not null;
    internal bool IsRunning => _softwarePump is { IsCompleted: false };
    internal Exception? LastError { get; private set; }
    internal event Action<Exception>? Failed;

    internal bool Matches(RazerChromaEffect effect, Color primary, Color secondary, bool counterclockwise) =>
        IsRunning && _softwareEffect == effect && _softwarePrimary == primary &&
        _softwareSecondary == secondary && _softwareDirection == counterclockwise;

    internal async Task StartAsync(RazerChromaEffect effect, Color primary, Color secondary, bool counterclockwise, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _changes.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            LastError = null;
            await StartCoreAsync(effect, primary, secondary, counterclockwise, linked.Token).ConfigureAwait(false);
        }
        finally { _changes.Release(); }
    }

    internal async Task StopAsync(bool fadeOut = false)
    {
        await _changes.WaitAsync().ConfigureAwait(false);
        try { await StopCoreAsync(fadeOut).ConfigureAwait(false); }
        finally { _changes.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        await StopAsync().ConfigureAwait(false);
    }

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidDataException or TimeoutException or InvalidOperationException or
            ArgumentOutOfRangeException or System.ComponentModel.Win32Exception or UnauthorizedAccessException;

    private static readonly TimeSpan SoftwareEffectFrameInterval =
        TimeSpan.FromSeconds(1d / HeadsetEffectRenderer.FramesPerSecond);

    /// <summary>Synapse blends the previous effect into the new one over ~1.5 s.</summary>
    private const double CrossfadeSeconds = 1.5;

    private StudioInputSampler? _softwareSampler;
    private IHeadsetFrameOutput? _softwareService;
    private CancellationTokenSource? _softwareCancellation;
    private Task? _softwarePump;
    private byte[]? _softwareLastFrame;
    private RazerChromaEffect? _softwareEffect;
    private Color _softwarePrimary;
    private Color _softwareSecondary;
    private bool _softwareDirection;

    /// <summary>A transient HID failure must not leave a frame effect frozen.</summary>
    private const int SoftwareEffectMaxWriteFailures = 10;

    private async Task StartCoreAsync(
        RazerChromaEffect effect,
        Color primary,
        Color secondary,
        bool counterclockwise,
        CancellationToken cancellationToken)
    {
        // Keep the frame that is on the strip so the new effect can blend from it.
        var crossfadeFrom = _softwareLastFrame;
        await StopCoreAsync().ConfigureAwait(false);

        var parameters = HeadsetEffectRenderer.CreateParameters(effect,
            new(primary.R, primary.G, primary.B), new(secondary.R, secondary.G, secondary.B),
            counterclockwise);
        // Only Audio Meter needs live input; the other effects are functions of time.
        var sampler = effect == RazerChromaEffect.AudioMeter ? new StudioInputSampler() : null;
        IHeadsetFrameOutput service = openOutput?.Invoke() ?? (IsNariUltimate
            ? new RazerAvneraHeadsetService(_connection.DevicePath, _diagnostic, _connection.FeatureReportByteLength, _connection.ProductId)
            : new RazerMakoXChromaService(_connection.DevicePath, _diagnostic, keepOpen: true));
        try
        {
            await service.SetCustomFrameEffectAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (sampler is not null)
            {
                await sampler.StartAsync(StudioInputSources.Audio, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();

            // Write the first frame here so a dead channel fails the click, not the pump.
            // During a crossfade the strip must keep showing the old frame until the
            // pump blends, so reuse it for this validation write instead of flashing
            // the new effect for one tick.
            var initial = crossfadeFrom ?? HeadsetEffectRenderer.Render(
                parameters, ReadSoftwareEffectInput(sampler), 0, service.FrameLedCount);
            await service.SetFrameAsync(initial, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            _softwareLastFrame = initial;
        }
        catch
        {
            if (sampler is not null)
            {
                try
                {
                    await sampler.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    _diagnostic?.Invoke($"mako-x effect capture dispose failed: {exception.Message}");
                }
            }

            try
            {
                await service.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"mako-x effect device dispose failed: {exception.Message}");
            }

            throw;
        }

        var stop = new CancellationTokenSource();
        _softwareSampler = sampler;
        _softwareService = service;
        _softwareCancellation = stop;
        _diagnostic?.Invoke(
            $"headset {_connection.ProductId:X4} effect pump: {effect} at {HeadsetEffectRenderer.FramesPerSecond:0} fps");
        _softwarePump = Task.Run(
            () => PumpSoftwareEffectAsync(
                parameters, sampler, service, crossfadeFrom, Stopwatch.GetTimestamp(), stop.Token),
            CancellationToken.None);
        _softwareEffect = effect;
        _softwarePrimary = primary;
        _softwareSecondary = secondary;
        _softwareDirection = counterclockwise;
    }

    private static StudioEffectInput ReadSoftwareEffectInput(StudioInputSampler? sampler) =>
        sampler?.Sample(1, RazerMakoXChromaService.LedCount) ?? default;

    /// <summary>320 ms linear ramp to black, matching Synapse's effect swap.</summary>
    private static async Task FadeOutAsync(
        IHeadsetFrameOutput service,
        byte[] frame,
        CancellationToken cancellationToken)
    {
        const int steps = 8;
        var faded = new byte[frame.Length];
        for (var step = 1; step <= steps; step++)
        {
            var scale = 1 - (step / (double)steps);
            for (var index = 0; index < frame.Length; index++)
            {
                faded[index] = (byte)(frame[index] * scale);
            }

            await service.SetFrameAsync(faded, cancellationToken).ConfigureAwait(false);
            await Task.Delay(40, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task StopCoreAsync(bool fadeOut = false)
    {
        var stop = _softwareCancellation;
        var pump = _softwarePump;
        var sampler = _softwareSampler;
        var service = _softwareService;
        _softwareCancellation = null;
        _softwarePump = null;
        _softwareSampler = null;
        _softwareService = null;
        _softwareEffect = null;

        stop?.Cancel();
        if (pump is not null)
        {
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (fadeOut && service is not null && _softwareLastFrame is { } lastFrame)
        {
            try
            {
                // Leaving the frame pump for a firmware effect has no source frames
                // to blend, so ramp the last frame down instead.
                await FadeOutAsync(service, lastFrame, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"mako-x effect fade-out failed: {exception.Message}");
            }
        }

        if (sampler is not null)
        {
            try
            {
                await sampler.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"mako-x effect capture stop failed: {exception.Message}");
            }
        }

        if (service is not null)
        {
            try
            {
                await service.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"mako-x effect device stop failed: {exception.Message}");
            }
        }

        // The strip no longer holds this frame once the pump has stopped or faded out.
        _softwareLastFrame = null;
        stop?.Dispose();
    }

    private async Task PumpSoftwareEffectAsync(
        StudioEffectParams parameters,
        StudioInputSampler? sampler,
        IHeadsetFrameOutput service,
        byte[]? crossfadeFrom,
        long startedAt,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(SoftwareEffectFrameInterval);
        byte[]? previous = null;
        var writeFailures = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var seconds = Stopwatch.GetElapsedTime(startedAt).TotalSeconds;
                var frame = HeadsetEffectRenderer.Render(
                    parameters, ReadSoftwareEffectInput(sampler), seconds, service.FrameLedCount);

                if (crossfadeFrom is not null && seconds < CrossfadeSeconds)
                {
                    var alpha = seconds / CrossfadeSeconds;
                    for (var index = 0; index < frame.Length; index++)
                    {
                        frame[index] = (byte)((crossfadeFrom[index] * (1 - alpha)) + (frame[index] * alpha));
                    }
                }
                // Breathing and Starlight spend whole phases on the same colour; the
                // device keeps the last frame, so repeat writes only waste HID time.
                if (previous is not null && frame.AsSpan().SequenceEqual(previous))
                {
                    continue;
                }

                try
                {
                    await service.SetFrameAsync(frame, cancellationToken).ConfigureAwait(false);
                    writeFailures = 0;
                    previous = frame;
                    _softwareLastFrame = frame;
                }
                catch (Exception exception) when (
                    !cancellationToken.IsCancellationRequested && IsExpectedException(exception))
                {
                    writeFailures++;
                    _diagnostic?.Invoke(
                        $"headset {_connection.ProductId:X4} effect frame failed ({writeFailures}/{SoftwareEffectMaxWriteFailures}): {exception.Message}");
                    if (writeFailures >= SoftwareEffectMaxWriteFailures) throw;
                    // The device can be busy during startup or a profile write; keep
                    // the pump alive and let the next tick retry instead of freezing
                    // on the first missed frame.
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"headset {_connection.ProductId:X4} effect stopped: {exception.Message}");
            if (ReferenceEquals(service, _softwareService))
            {
                LastError = exception;
                Failed?.Invoke(exception);
            }
        }
    }
}
