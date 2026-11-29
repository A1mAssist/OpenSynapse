using System.Globalization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerApBleHeadsetViewModel
{
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private string ProfileDeviceKey => "ble:" + _device.Id;

    private async Task PersistAsync(ProfileDocument? document, string? profileName,
        Action<HeadsetProfileSettings> mutate, CancellationToken token)
    {
        if (document is not null && (document != _getProfile?.Invoke() || document.ActiveProfileName != profileName))
            throw new InvalidOperationException("Profile changed while applying the audio setting.");
        if (!await HeadsetProfilePersistence.SaveAsync(document, _saveProfile, ProfileDeviceKey, mutate, token))
            throw new IOException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
    }

    private static void SetProfileControl(HeadsetProfileSettings settings, RazerApBleControl control, int value)
    {
        switch (control)
        {
            case RazerApBleControl.Volume: settings.VolumePercent = value; break;
            case RazerApBleControl.Sidetone: settings.SideTone = value; break;
            case RazerApBleControl.SpeakerMute: settings.SpeakerMute = value == 1; break;
            case RazerApBleControl.MicrophoneVolume: settings.MicrophoneVolumePercent = value; break;
            case RazerApBleControl.MicrophoneMute: settings.MicrophoneMute = value == 1; break;
            case RazerApBleControl.GameMode: settings.GameModeEnabled = value == 1; break;
            case RazerApBleControl.Thx: settings.ThxSpatialEnabled = value == 1; break;
            case RazerApBleControl.Multipoint: settings.MultipointEnabled = value == 1; break;
            case RazerApBleControl.Dnd: settings.Dnd = value == 1; break;
            case RazerApBleControl.MicNoiseReduction: settings.NoiseSuppression = value == 1; break;
            case RazerApBleControl.VoicePrompt: settings.VoicePrompts = value == 1; break;
            case RazerApBleControl.Gesture: settings.GestureControl = value == 1; break;
            case RazerApBleControl.AudioSource: settings.AudioSourceIndex = value; break;
            case RazerApBleControl.AutoPowerOff: settings.AutoShutdownMinutes = value / 60; break;
            case RazerApBleControl.ChromaBrightness: settings.ChromaBrightness = value; break;
        }
    }

    private static int? ProfileControl(HeadsetProfileSettings settings, RazerApBleControl control) => control switch
    {
        RazerApBleControl.Volume => settings.VolumePercent,
        RazerApBleControl.Sidetone => settings.SideTone,
        RazerApBleControl.SpeakerMute => Bool(settings.SpeakerMute),
        RazerApBleControl.MicrophoneVolume => settings.MicrophoneVolumePercent,
        RazerApBleControl.MicrophoneMute => Bool(settings.MicrophoneMute),
        RazerApBleControl.GameMode => Bool(settings.GameModeEnabled),
        RazerApBleControl.Thx => Bool(settings.ThxSpatialEnabled),
        RazerApBleControl.Multipoint => Bool(settings.MultipointEnabled),
        RazerApBleControl.Dnd => Bool(settings.Dnd),
        RazerApBleControl.MicNoiseReduction => Bool(settings.NoiseSuppression),
        RazerApBleControl.VoicePrompt => Bool(settings.VoicePrompts),
        RazerApBleControl.Gesture => Bool(settings.GestureControl),
        RazerApBleControl.AudioSource => settings.AudioSourceIndex,
        RazerApBleControl.AutoPowerOff => settings.AutoShutdownMinutes * 60,
        RazerApBleControl.ChromaBrightness => settings.ChromaBrightness,
        _ => null,
    };

    private static int? Bool(bool? value) => value is { } known ? known ? 1 : 0 : null;

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(PowerSourceKind powerSource, CancellationToken cancellationToken = default)
    {
        _autoApplyCancellation?.Cancel();
        _pendingWrites.Clear();
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _service is null) return;
            _isBusy = true;
            SetBusy();
            await ApplyPersistedProfileCoreAsync(powerSource, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { SetError(exception.Message); }
        finally { _isBusy = false; SetBusy(); _sessionGate.Release(); }
    }

    private async Task ApplyPersistedProfileCoreAsync(PowerSourceKind powerSource, CancellationToken token)
    {
        if (_service is not { } service || _getProfile?.Invoke() is not { } document || _lastState is null) return;
        var settings = ProfileResolver.ResolveHeadset(document, powerSource, ProfileDeviceKey);
        var errors = new List<string>();
        foreach (var control in Enum.GetValues<RazerApBleControl>())
        {
            if (ProfileControl(settings, control) is not { } value) continue;
            if (!_lastState.Controls.TryGetValue(control, out var current))
            {
                errors.Add($"{control}: unavailable on this device");
                continue;
            }
            if (current == value) continue;
            await AttemptAsync(() => service.SetControlAsync(control, value, token));
        }
        if (settings.AncModeIndex is { } mode && _hasAnc)
        {
            var level = (byte)(settings.AncLevel ?? 0);
            await AttemptAsync(() => service.SetAncVerifiedAsync(
                mode == 0 ? (byte)0 : mode == 1 ? level == 0 ? (byte)0x50 : (byte)0 : (byte)1,
                mode == 0 ? (byte)0 : level, token));
        }
        await ReplayEqAsync(settings.EqPreset, settings.EqBands, false);
        await ReplayEqAsync(settings.MicEqPreset, settings.MicEqBands, true);
        await ReplayChromaAsync(service, settings, token, errors);
        Apply(await service.ReadStateAsync(token));
        if (errors.Count > 0) SetError(string.Join(" · ", errors));

        async Task AttemptAsync(Func<Task> apply)
        {
            try { await apply(); }
            catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception.Message); }
        }

        async Task ReplayEqAsync(string? presetText, Dictionary<string, int>? bands, bool microphone)
        {
            if (presetText is null) return;
            var presets = microphone ? RazerApBleFamilyCatalog.MicrophonePresets(_family) : RazerApBleFamilyCatalog.SpeakerPresets(_family);
            if (!byte.TryParse(presetText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var preset) || !presets.Contains(preset))
            {
                errors.Add("EQ: saved preset is not supported by this family");
                return;
            }
            var type = microphone ? RazerApBleAudioDeviceType.Microphone : RazerApBleAudioDeviceType.Speaker;
            var group = microphone ? _micEqGroup : _eqGroup;
            await AttemptAsync(async () =>
            {
                if (preset == (microphone ? 63 : 31))
                {
                    if (bands is null || bands.Count != 10 || Enumerable.Range(0, 10).Any(index => !bands.ContainsKey(index.ToString(CultureInfo.InvariantCulture))))
                        throw new InvalidDataException("AP-BLE custom EQ requires ten saved bands.");
                    var encoded = Enumerable.Range(0, 10).Select(index => RazerApBleProtocol.EncodeEqLevel(bands[index.ToString(CultureInfo.InvariantCulture)])).ToArray();
                    await service.SetCustomEqAsync(encoded, type, group, token);
                }
                else await service.SetEqPresetAsync(preset, type, group, token);
            });
        }
    }
}
