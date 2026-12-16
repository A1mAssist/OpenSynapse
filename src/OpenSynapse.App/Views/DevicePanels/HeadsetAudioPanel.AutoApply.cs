using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class HeadsetAudioPanel
{
    private readonly SettingApplyQueue _audioApplyQueue = new();

    private void GipControlLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not StackPanel group || group.Tag is not null) return;
        group.Tag = true;
        SettingAutoApply.Attach(group, _audioApplyQueue, () => ViewModel, () =>
        {
            if (ViewModel is not { } target || group.DataContext is not GipControlRow row ||
                !HasOperationRunner || target.PrepareGipControlApply(row) is not { } apply) return null;
            return async () =>
            {
                string? error = null;
                await RunOperationAsync(target, async (vm, token) =>
                {
                    if (!ReferenceEquals(ViewModel, target)) throw new OperationCanceledException();
                    error = await apply(token);
                }, Lifetime);
                return error;
            };
        });
    }

    private void InitializeAutoApply()
    {
        AttachAudioSetting(ThxSpatialGroup, HeadsetAudioSetting.ThxSpatial);
        AttachAudioSetting(ThxPresetGroup, HeadsetAudioSetting.ThxPreset);
        AttachAudioSetting(ThxBandsGroup, HeadsetAudioSetting.ThxBands);
        AttachAudioSetting(ThxNormalizationGroup, HeadsetAudioSetting.ThxNormalization);
        AttachAudioSetting(ThxVoiceClarityGroup, HeadsetAudioSetting.ThxVoiceClarity);
        AttachAudioSetting(ThxBassBoostGroup, HeadsetAudioSetting.ThxBassBoost);
        AttachAudioSetting(ThxSidetoneGroup, HeadsetAudioSetting.ThxSidetone);
        AttachAudioSetting(ThxCaptureNormalizationGroup, HeadsetAudioSetting.ThxCaptureNormalization);
        AttachAudioSetting(ThxCaptureVocalClarityGroup, HeadsetAudioSetting.ThxCaptureVocalClarity);
        AttachAudioSetting(ThxCaptureNoiseReductionGroup, HeadsetAudioSetting.ThxCaptureNoiseReduction);
        AttachAudioSetting(ThxCaptureVoiceGateGroup, HeadsetAudioSetting.ThxCaptureVoiceGate);
        AttachAudioSetting(EqPresetGroup, HeadsetAudioSetting.EqPreset);
        AttachAudioSetting(EqBandsGroup, HeadsetAudioSetting.EqBands);
        AttachAudioSetting(MicEqBandsGroup, HeadsetAudioSetting.MicEqBands);
        AttachAudioSetting(GipMicPresetGroup, HeadsetAudioSetting.GipMicPreset);
        AttachAudioSetting(BassGroup, HeadsetAudioSetting.Bass);
        AttachAudioSetting(SpatialModeGroup, HeadsetAudioSetting.SpatialMode);
        AttachAudioSetting(AudioOutputSourceGroup, HeadsetAudioSetting.AudioOutputSource);
        AttachAudioSetting(MicrophoneGroup, HeadsetAudioSetting.Microphone);
        AttachAudioSetting(SeirenSampleRateGroup, HeadsetAudioSetting.MicrophoneSampleRate);
        AttachAudioSetting(SourceGroup, HeadsetAudioSetting.Source);
        AttachAudioSetting(NoiseGroup, HeadsetAudioSetting.Noise);
        AttachAudioSetting(AncGroup, HeadsetAudioSetting.Anc);
        AttachAudioSetting(AdvancedGroup, HeadsetAudioSetting.Advanced);
        AttachAudioSetting(TouchControlsGroup, HeadsetAudioSetting.TapSpeed);
        AttachAudioSetting(MicProcessingGroup, HeadsetAudioSetting.MicProcessing);
        AttachAudioSetting(CamyT1Group, HeadsetAudioSetting.CamyT1);
        AttachAudioSetting(MicMonitoringGroup, HeadsetAudioSetting.MicMonitoring);
        AttachAudioSetting(MicMonitoringVolumeGroup, HeadsetAudioSetting.MicMonitoringVolume);
        AttachAudioSetting(ParametricEqGroup, HeadsetAudioSetting.ParametricEq);
        AttachAudioSetting(CompressorGroup, HeadsetAudioSetting.Compressor);
        AttachAudioSetting(HapticsGroup, HeadsetAudioSetting.Haptics);
        AttachAudioSetting(AutoSleepGroup, HeadsetAudioSetting.AutoSleep);
    }

    private void AttachAudioSetting(StackPanel group, HeadsetAudioSetting setting) =>
        SettingAutoApply.Attach(group, _audioApplyQueue, () => ViewModel, () =>
        {
            if (ViewModel is not { } target || !HasOperationRunner ||
                Lifetime.IsCancellationRequested || target.PrepareAutoApply(setting) is not { } apply)
                return null;

            var lifetime = Lifetime;
            return async () =>
            {
                string? error = AppStrings.Text("RazerHeadsetTransportUnavailable");
                await RunOperationAsync(target, async (vm, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(ViewModel, target) || !ReferenceEquals(vm, target))
                        throw new OperationCanceledException();

                    // Restore the captured draft only after polling/earlier writes release the gate.
                    error = await apply(token);
                }, lifetime);
                return error;
            };
        });
}
