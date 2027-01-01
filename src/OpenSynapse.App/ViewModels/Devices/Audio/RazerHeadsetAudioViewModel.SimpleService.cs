using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Audio;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private IRazerSimpleServiceAudioController? _simpleServiceAudio;
    private double _micMonitoringVolume = 70;
    private bool _hasSimpleServiceSidetone;

    private bool IsSimpleServiceAudio => _connection.ProductId == 0x059F;

    public double MicMonitoringVolume
    {
        get => _micMonitoringVolume;
        set
        {
            if (!SetField(ref _micMonitoringVolume, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(MicMonitoringVolumeText));
        }
    }

    public string MicMonitoringVolumeText => $"{Math.Round(MicMonitoringVolume)}%";

    public Visibility MicMonitoringVolumeVisibility =>
        IsSimpleServiceAudio && _hasMicMonitoring && _hasSimpleServiceSidetone
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void ApplySimpleServiceAudioState(RazerSimpleServiceAudioState state)
    {
        if (state.Microphone is { } microphone)
        {
            MicVolume = microphone.VolumePercent;
            _hasMicVolume = true;
            // 059F is isHwMicMuteOnly: the hardware mute is what the bundle presents as
            // the microphone's enabled state; the capture endpoint still supplies volume.
            if (!_hasMicMuted)
            {
                MicMuted = microphone.Muted;
                _hasMicMuted = true;
            }
            ConfirmAudioSetting(HeadsetAudioSetting.Microphone, (MicMuted, MicVolume));
            OnPropertyChanged(nameof(MicVolumeVisibility));
            OnPropertyChanged(nameof(MicCardVisibility));
            OnPropertyChanged(nameof(MicMuteVisibility));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
        else
        {
            _hasMicVolume = false;
            OnPropertyChanged(nameof(MicVolumeVisibility));
            OnPropertyChanged(nameof(MicCardVisibility));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }

        if (state.Sidetone is { } sidetone)
        {
            MicMonitoringEnabled = !sidetone.Muted;
            MicMonitoringVolume = sidetone.VolumePercent;
            _sidetonePercent = (byte)Math.Round(MicMonitoringVolume);
            _hasMicMonitoring = true;
            _hasSimpleServiceSidetone = true;
            ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoring, MicMonitoringEnabled);
            ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoringVolume, MicMonitoringVolume);
            OnPropertyChanged(nameof(MicMonitoringVisibility));
            OnPropertyChanged(nameof(MicMonitoringVolumeVisibility));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
        else
        {
            _hasMicMonitoring = false;
            _hasSimpleServiceSidetone = false;
            OnPropertyChanged(nameof(MicMonitoringVisibility));
            OnPropertyChanged(nameof(MicMonitoringVolumeVisibility));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
    }

    private async Task RefreshSimpleServiceAudioAsync(CancellationToken cancellationToken)
    {
        if (!IsSimpleServiceAudio || _simpleServiceAudio is null) return;
        try
        {
            ApplySimpleServiceAudioState(await _simpleServiceAudio.ReadAsync(cancellationToken));
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"headset simpleService read failed: {exception.Message}");
        }
    }

    private async Task WriteSimpleServiceMicrophoneStateAsync(
        bool? muted,
        byte? volume,
        bool previousMuted,
        byte previousVolume,
        CancellationToken cancellationToken)
    {
        if (muted is bool targetMuted)
        {
            await using var service = OpenMxicService();
            await service.SetMicMuteAsync(targetMuted, cancellationToken);
        }

        if (volume is not byte targetVolume || _simpleServiceAudio is null) return;
        try
        {
            await _simpleServiceAudio.WriteMicrophoneVolumeAsync(targetVolume, cancellationToken);
        }
        catch
        {
            if (muted is not null)
            {
                try
                {
                    await using var restore = OpenMxicService();
                    await restore.SetMicMuteAsync(previousMuted, CancellationToken.None);
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    _diagnostic?.Invoke(
                        $"headset microphone mute rollback failed: {exception.Message}");
                }
            }

            try
            {
                await _simpleServiceAudio.WriteMicrophoneVolumeAsync(
                    previousVolume, CancellationToken.None);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke(
                    $"headset microphone volume rollback failed: {exception.Message}");
            }
            throw;
        }
    }

    private async Task WriteSimpleServiceMicrophoneAsync(CancellationToken cancellationToken)
    {
        if (_simpleServiceAudio is null) return;
        (bool Muted, double Volume) previous = ConfirmedAudioValue(
            HeadsetAudioSetting.Microphone, (MicMuted, MicVolume));
        bool? targetMuted = _hasMicMuted && MicMuted != previous.Muted ? MicMuted : null;
        var targetVolume = _hasMicVolume && Math.Round(MicVolume) != Math.Round(previous.Volume)
            ? (byte?)Math.Clamp((int)Math.Round(MicVolume), 0, 100)
            : null;
        if (targetMuted is null && targetVolume is null) return;
        var settingsBefore = ResolveHeadsetProfileSettings();
        var savedMuted = settingsBefore?.MicrophoneMute;
        var savedVolume = settingsBefore?.MicrophoneVolumePercent;
        var previousVolume = (byte)Math.Clamp((int)Math.Round(previous.Volume), 0, 100);
        if (!await RunWriteCoreAsync(
                token => WriteSimpleServiceMicrophoneStateAsync(
                    targetMuted, targetVolume, previous.Muted, previousVolume, token),
                cancellationToken))
        {
            MicMuted = previous.Muted;
            MicVolume = previous.Volume;
            return;
        }

        var confirmedVolume = targetVolume ?? previousVolume;
        ConfirmAudioSetting(HeadsetAudioSetting.Microphone,
            (targetMuted ?? previous.Muted, (double)confirmedVolume));
        await SaveHeadsetSettingAsync(
            settings =>
            {
                if (targetMuted is not null) settings.MicrophoneMute = targetMuted;
                if (targetVolume is byte writtenVolume)
                {
                    settings.MicrophoneVolumePercent = writtenVolume;
                }
            },
            settings =>
            {
                if (targetMuted is not null) settings.MicrophoneMute = savedMuted;
                if (targetVolume is not null) settings.MicrophoneVolumePercent = savedVolume;
            },
            () =>
            {
                MicMuted = previous.Muted;
                MicVolume = previous.Volume;
                ConfirmAudioSetting(HeadsetAudioSetting.Microphone, previous);
            },
            token => WriteSimpleServiceMicrophoneStateAsync(
                targetMuted is not null ? previous.Muted : null,
                targetVolume is not null ? previousVolume : null,
                previous.Muted,
                previousVolume,
                token),
            cancellationToken);
    }

    private void RestoreSimpleServiceMonitoringUi(
        bool enabled,
        double percent,
        byte sidetonePercent)
    {
        MicMonitoringEnabled = enabled;
        MicMonitoringVolume = percent;
        _sidetonePercent = sidetonePercent;
        ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoring, enabled);
        ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoringVolume, percent);
    }

    private async Task WriteSimpleServiceMicMonitoringAsync(CancellationToken cancellationToken)
    {
        if (_simpleServiceAudio is null) return;
        var previousEnabled = ConfirmedAudioValue(HeadsetAudioSetting.MicMonitoring, MicMonitoringEnabled);
        var previousPercent = ConfirmedAudioValue(HeadsetAudioSetting.MicMonitoringVolume, MicMonitoringVolume);
        var previousSidetone = _sidetonePercent;
        var targetEnabled = MicMonitoringEnabled;
        var targetPercent = (byte)Math.Clamp((int)Math.Round(MicMonitoringVolume), 0, 100);
        if (!await RunWriteCoreAsync(
                token => _simpleServiceAudio.WriteSidetoneAsync(!targetEnabled, targetPercent, token),
                cancellationToken))
        {
            RestoreSimpleServiceMonitoringUi(previousEnabled, previousPercent, previousSidetone);
            return;
        }

        _sidetonePercent = targetPercent;
        ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoring, targetEnabled);
        ConfirmAudioSetting(HeadsetAudioSetting.MicMonitoringVolume, (double)targetPercent);
        await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.MicMonitoringEnabled = targetEnabled;
                settings.SideTone = targetPercent;
            },
            settings =>
            {
                settings.MicMonitoringEnabled = previousEnabled;
                settings.SideTone = (int)Math.Round(previousPercent);
            },
            () => RestoreSimpleServiceMonitoringUi(
                previousEnabled, previousPercent, previousSidetone),
            token => _simpleServiceAudio.WriteSidetoneAsync(
                !previousEnabled, (byte)Math.Round(previousPercent), token),
            cancellationToken);
    }

    [ProfileSetting("headset.mic-monitoring-volume", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicMonitoringVolumeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSimpleServiceAudio || _simpleServiceAudio is null) return;
        await WriteSimpleServiceMicMonitoringAsync(cancellationToken);
    }
}
