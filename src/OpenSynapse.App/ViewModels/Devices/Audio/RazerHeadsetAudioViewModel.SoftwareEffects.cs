using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly bool _ownsRuntime;
    internal HeadsetAudioRuntime Runtime { get; }
    private Action<Exception>? _runtimeFailure;

    private void ObserveRuntimeErrors()
    {
        var editor = new WeakReference<RazerHeadsetAudioViewModel>(this);
        _runtimeFailure = exception =>
        {
            if (!editor.TryGetTarget(out var vm)) return;
            vm._dispatcher?.TryEnqueue(() =>
            {
                if (vm._disposed != 0 || !ReferenceEquals(vm.Runtime.Lighting.LastError, exception)) return;
                vm.ErrorText = vm.IsNariUltimate ? AppStrings.Text("RazerHeadsetTransportUnavailable") : exception.Message;
                vm.OperationStatusText = string.Empty;
            });
        };
        Runtime.Lighting.Failed += _runtimeFailure;
    }

    private bool UsesFrameOutput(RazerChromaEffect effect) =>
        IsJolie && IsSoftwareRenderedEffect(effect) ||
        IsNariUltimate && effect is RazerChromaEffect.Breathing or RazerChromaEffect.Spectrum;

    internal bool HasRunningSoftwareEffect => Runtime.Lighting.IsRunning;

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

    private Task StartSoftwareEffectCoreAsync(RazerChromaEffect effect, Color primary, Color secondary,
        int directionIndex, CancellationToken token) =>
        Runtime.Lighting.StartAsync(effect, primary, secondary, Counterclockwise(directionIndex), token);

    private bool Counterclockwise(int directionIndex) =>
        MakoXWheelDirections[Math.Clamp(directionIndex, 0, DirectionOptionCount - 1)].Counterclockwise;

    private Task StopSoftwareEffectCoreAsync(bool fadeOut = false) => Runtime.Lighting.StopAsync(fadeOut);

    /// <summary>
    /// Restarts the persisted frame effect after a launch or a profile replay.
    /// The frame pump is not persistent across process restarts, unlike the six
    /// firmware effects, so the saved effect has to be streamed again.
    /// </summary>
    private async Task ResumeSoftwareEffectIfNeededAsync(CancellationToken cancellationToken)
    {
        var effect = LightingEffects[SelectedLightingEffectIndex];
        if (!UsesFrameOutput(effect)) return;
        if (Runtime.Lighting.Matches(effect, PrimaryColor, SecondaryColor, Counterclockwise(SelectedWaveDirectionIndex)))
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

}
