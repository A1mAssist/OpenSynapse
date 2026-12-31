using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private static readonly TimeSpan SoftwareEffectFrameInterval =
        TimeSpan.FromSeconds(1d / HeadsetEffectRenderer.FramesPerSecond);

    /// <summary>Synapse blends the previous effect into the new one over ~1.5 s.</summary>
    private const double CrossfadeSeconds = 1.5;

    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();
    private StudioInputSampler? _softwareSampler;
    private IHeadsetFrameOutput? _softwareService;
    private CancellationTokenSource? _softwareCancellation;
    private Task? _softwarePump;
    private byte[]? _softwareLastFrame;
    private RazerChromaEffect? _softwareEffect;
    private Color _softwarePrimary;
    private Color _softwareSecondary;
    private int _softwareDirection;

    /// <summary>A transient HID failure must not leave a frame effect frozen.</summary>
    private const int SoftwareEffectMaxWriteFailures = 10;

    private bool UsesFrameOutput(RazerChromaEffect effect) =>
        IsJolie && IsSoftwareRenderedEffect(effect) ||
        IsNariUltimate && effect is RazerChromaEffect.Breathing or RazerChromaEffect.Spectrum;

    internal bool HasRunningSoftwareEffect => _softwarePump is { IsCompleted: false };

    /// <summary>
    /// Stops a 25 fps light stream for an idle/locked session without fading or
    /// writing Off. The saved effect remains selected and is replayed on resume.
    /// </summary>
    internal Task StopSoftwareEffectForSystemPauseAsync() =>
        IsJolie || IsNariUltimate
            ? StopSoftwareEffectCoreAsync(fadeOut: false)
            : Task.CompletedTask;

    internal Task ResumeSoftwareEffectAfterSystemPauseAsync(CancellationToken cancellationToken) =>
        ResumeSoftwareEffectIfNeededAsync(cancellationToken);

    // On Mako X, firmware reports all streamed effects as CustomFrame.
    internal static bool IsSoftwareRenderedEffect(RazerChromaEffect effect) =>
        effect is RazerChromaEffect.Static or RazerChromaEffect.Breathing or
            RazerChromaEffect.Spectrum or
            RazerChromaEffect.Wheel or RazerChromaEffect.Starlight or
            RazerChromaEffect.Fire or RazerChromaEffect.AudioMeter or
            RazerChromaEffect.CustomFrame;

    private async Task<bool> RunSoftwareEffectAsync(
        RazerChromaEffect effect,
        RazerChromaEffect fallbackEffect,
        Color fallbackPrimary,
        Color fallbackSecondary,
        int fallbackDirection,
        CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return false;
        try
        {
            await StartSoftwareEffectCoreAsync(
                effect, PrimaryColor, SecondaryColor, SelectedWaveDirectionIndex, cancellationToken)
                .ConfigureAwait(true);
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
            if (fallbackEffect != RazerChromaEffect.CustomFrame)
            {
                try
                {
                    await RestoreEffectAsync(
                        fallbackEffect, fallbackPrimary, fallbackSecondary, fallbackDirection, CancellationToken.None)
                        .ConfigureAwait(true);
                }
                catch (Exception restore) when (IsExpectedException(restore))
                {
                    _diagnostic?.Invoke($"mako-x effect restore failed: {restore.Message}");
                }
            }

            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartSoftwareEffectCoreAsync(
        RazerChromaEffect effect,
        Color primary,
        Color secondary,
        int directionIndex,
        CancellationToken cancellationToken)
    {
        // Keep the frame that is on the strip so the new effect can blend from it.
        var crossfadeFrom = _softwareLastFrame;
        await StopSoftwareEffectCoreAsync().ConfigureAwait(true);

        var parameters = HeadsetEffectRenderer.CreateParameters(effect,
            new(primary.R, primary.G, primary.B), new(secondary.R, secondary.G, secondary.B),
            MakoXWheelDirections[Math.Clamp(directionIndex, 0, DirectionOptionCount - 1)].Counterclockwise);
        // Only Audio Meter needs live input; the other effects are functions of time.
        var sampler = effect == RazerChromaEffect.AudioMeter ? new StudioInputSampler() : null;
        IHeadsetFrameOutput service = IsNariUltimate
            ? OpenAvneraService()
            : new RazerMakoXChromaService(_connection.DevicePath, _diagnostic, keepOpen: true);
        try
        {
            await service.SetCustomFrameEffectAsync(cancellationToken).ConfigureAwait(true);
            if (sampler is not null)
            {
                await sampler.StartAsync(StudioInputSources.Audio, cancellationToken).ConfigureAwait(true);
            }

            // Write the first frame here so a dead channel fails the click, not the pump.
            // During a crossfade the strip must keep showing the old frame until the
            // pump blends, so reuse it for this validation write instead of flashing
            // the new effect for one tick.
            var initial = crossfadeFrom ?? HeadsetEffectRenderer.Render(
                parameters, ReadSoftwareEffectInput(sampler), 0, service.FrameLedCount);
            await service.SetFrameAsync(initial, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            _softwareLastFrame = initial;
        }
        catch
        {
            if (sampler is not null)
            {
                try
                {
                    await sampler.DisposeAsync().ConfigureAwait(true);
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    _diagnostic?.Invoke($"mako-x effect capture dispose failed: {exception.Message}");
                }
            }

            try
            {
                await service.DisposeAsync().ConfigureAwait(true);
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
        _softwareDirection = directionIndex;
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

    private async Task StopSoftwareEffectCoreAsync(bool fadeOut = false)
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
                await pump.ConfigureAwait(true);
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
                await FadeOutAsync(service, lastFrame, CancellationToken.None).ConfigureAwait(true);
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
                await sampler.DisposeAsync().ConfigureAwait(true);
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
                await service.DisposeAsync().ConfigureAwait(true);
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

    /// <summary>
    /// Restarts the persisted frame effect after a launch or a profile replay.
    /// The frame pump is not persistent across process restarts, unlike the six
    /// firmware effects, so the saved effect has to be streamed again.
    /// </summary>
    private async Task ResumeSoftwareEffectIfNeededAsync(CancellationToken cancellationToken)
    {
        var effect = LightingEffects[SelectedLightingEffectIndex];
        if (!UsesFrameOutput(effect)) return;
        if (_softwarePump is { IsCompleted: false } &&
            _softwareEffect == effect &&
            _softwarePrimary == PrimaryColor &&
            _softwareSecondary == SecondaryColor &&
            _softwareDirection == SelectedWaveDirectionIndex)
        {
            return;
        }

        await StartSoftwareEffectCoreAsync(
            effect, PrimaryColor, SecondaryColor, SelectedWaveDirectionIndex, cancellationToken)
            .ConfigureAwait(true);
    }

    private Task RestoreEffectAsync(
        RazerChromaEffect effect,
        Color primary,
        Color secondary,
        int directionIndex,
        CancellationToken cancellationToken) =>
        // Routes to the frame pump for software effects and to class 0x0F otherwise.
        WriteChromaEffectHardwareAsync(effect, primary, secondary, directionIndex, cancellationToken);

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
            if (_dispatcher is { } dispatcher)
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(service, _softwareService)) return;
                    ErrorText = IsNariUltimate ? AppStrings.Text("RazerHeadsetTransportUnavailable") : exception.Message;
                    OperationStatusText = string.Empty;
                });
            }
        }
    }
}
