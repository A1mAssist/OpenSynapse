using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerApBleHeadsetViewModel
{
    private bool _applyingState;
    private RazerApBleState? _lastState;
    private readonly RazerApBleFamily _family;
    private bool _speakerMute, _microphoneMute, _micNoiseReduction, _voicePrompt, _gesture;
    private double _microphoneVolume;
    private int _audioSourceIndex;
    private CancellationTokenSource? _autoApplyCancellation;
    private readonly Dictionary<string, Func<Task>> _pendingWrites = [];

    public bool SpeakerMute { get => _speakerMute; set => SetField(ref _speakerMute, value); }
    public bool MicrophoneMute { get => _microphoneMute; set => SetField(ref _microphoneMute, value); }
    public bool MicNoiseReduction { get => _micNoiseReduction; set => SetField(ref _micNoiseReduction, value); }
    public bool VoicePrompt { get => _voicePrompt; set => SetField(ref _voicePrompt, value); }
    public bool Gesture { get => _gesture; set => SetField(ref _gesture, value); }
    public double MicrophoneVolume { get => _microphoneVolume; set => SetField(ref _microphoneVolume, Math.Clamp(value, 0, 100)); }
    public int AudioSourceIndex { get => _audioSourceIndex; set { if (value is >= 0 and <= 3) SetField(ref _audioSourceIndex, value); } }
    public IReadOnlyList<string> AudioSourceOptions => ["Bluetooth", "2.4 GHz", "USB", "3.5 mm"];
    public string WearingText => _lastState?.Wearing is { Length: 2 } wearing
        ? $"L: {WearingLabel(wearing[0])} · R: {WearingLabel(wearing[1])}" : "—";
    private static string WearingLabel(byte value) => value switch
    {
        1 => AppStrings.Text("ApBleWearingOn"),
        0 => AppStrings.Text("ApBleWearingOff"),
        _ => "—",
    };
    public Visibility SpeakerMuteVisibility => ControlVisibility(RazerApBleControl.SpeakerMute);
    public Visibility MicrophoneVolumeVisibility => ControlVisibility(RazerApBleControl.MicrophoneVolume);
    public Visibility MicrophoneMuteVisibility => ControlVisibility(RazerApBleControl.MicrophoneMute);
    public Visibility MicNoiseReductionVisibility => ControlVisibility(RazerApBleControl.MicNoiseReduction);
    public Visibility VoicePromptVisibility => ControlVisibility(RazerApBleControl.VoicePrompt);
    public Visibility GestureVisibility => ControlVisibility(RazerApBleControl.Gesture);
    public Visibility AudioSourceVisibility => ControlVisibility(RazerApBleControl.AudioSource);
    public Visibility WearingVisibility => Visible(_lastState?.Wearing is not null);
    public Visibility ChromaEffectVisibility => Visible(_lastState?.ChromaPayload is not null);
    public Visibility ChromaBrightnessVisibility => ControlVisibility(RazerApBleControl.ChromaBrightness);
    private Visibility ControlVisibility(RazerApBleControl control) => Visible(_lastState?.Controls.ContainsKey(control) == true);

    private void ApplyAdditionalState(RazerApBleState state)
    {
        if (state.ChromaPayload is { Length: >= 7 } chroma && chroma[0] is 1 or 2)
            _chromaPrimaryColor = Color.FromArgb(255, chroma[4], chroma[5], chroma[6]);
        _hasVolume = state.Controls.ContainsKey(RazerApBleControl.Volume);
        _hasSidetone = state.Controls.ContainsKey(RazerApBleControl.Sidetone);
        _hasAutoPowerOff = state.Controls.ContainsKey(RazerApBleControl.AutoPowerOff);
        foreach (var (control, value) in state.Controls)
        {
            switch (control)
            {
                case RazerApBleControl.SpeakerMute: _speakerMute = value == 1; break;
                case RazerApBleControl.MicrophoneMute: _microphoneMute = value == 1; break;
                case RazerApBleControl.MicrophoneVolume: _microphoneVolume = value; break;
                case RazerApBleControl.MicNoiseReduction: _micNoiseReduction = value == 1; break;
                case RazerApBleControl.VoicePrompt: _voicePrompt = value == 1; break;
                case RazerApBleControl.Gesture: _gesture = value == 1; break;
                case RazerApBleControl.AudioSource: _audioSourceIndex = value; break;
            }
        }
        ApplyEqualizerState(state);
    }

    private Task ApplyControlAsync(RazerApBleControl control, int value, CancellationToken token) => WriteAsync(async service =>
    {
        if (_lastState?.Controls.ContainsKey(control) != true) throw new NotSupportedException($"{control} has no valid device readback.");
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        var previous = await service.SetControlAsync(control, value, token);
        try { await PersistAsync(document, profileName, settings => SetProfileControl(settings, control, value), token); }
        catch (Exception failure)
        {
            try { await service.SetControlAsync(control, previous, CancellationToken.None); }
            catch (Exception rollback) { throw new IOException("Profile save failed; hardware recovery also failed.", new AggregateException(failure, rollback)); }
            throw;
        }
    }, token);

    private void QueueAutoApply(string? property)
    {
        if (_applyingState || _disposed || _service is null || _isBusy || property is null) return;
        Func<Task>? operation = property switch
        {
            nameof(Volume) => () => ApplyVolumeAsync(),
            nameof(Sidetone) => () => ApplySidetoneAsync(),
            nameof(GameMode) => () => ApplyGameModeAsync(),
            nameof(ThxSpatial) => () => ApplyThxAsync(),
            nameof(Multipoint) => () => ApplyMultipointAsync(),
            nameof(Dnd) => () => ApplyDndAsync(),
            nameof(AncModeIndex) or nameof(AncLevel) => () => ApplyAncAsync(),
            nameof(SelectedAutoPowerOffIndex) => () => ApplyAutoPowerOffAsync(),
            nameof(ChromaBrightness) => () => ApplyChromaBrightnessAsync(),
            nameof(SelectedChromaEffectIndex) or nameof(ChromaPrimaryColor) => () => ApplyChromaEffectAsync(),
            nameof(SelectedEqPresetIndex) => () => ApplyEqPresetAsync(),
            nameof(SelectedMicEqPresetIndex) => () => ApplyEqualizerAsync(true, false, CancellationToken.None),
            nameof(CustomEqBands) => () => ApplyEqualizerAsync(false, true, CancellationToken.None),
            nameof(MicCustomEqBands) => () => ApplyEqualizerAsync(true, true, CancellationToken.None),
            nameof(SpeakerMute) => () => ApplyControlAsync(RazerApBleControl.SpeakerMute, SpeakerMute ? 1 : 0, CancellationToken.None),
            nameof(MicrophoneMute) => () => ApplyControlAsync(RazerApBleControl.MicrophoneMute, MicrophoneMute ? 1 : 0, CancellationToken.None),
            nameof(MicrophoneVolume) => () => ApplyControlAsync(RazerApBleControl.MicrophoneVolume, (int)Math.Round(MicrophoneVolume), CancellationToken.None),
            nameof(MicNoiseReduction) => () => ApplyControlAsync(RazerApBleControl.MicNoiseReduction, MicNoiseReduction ? 1 : 0, CancellationToken.None),
            nameof(VoicePrompt) => () => ApplyControlAsync(RazerApBleControl.VoicePrompt, VoicePrompt ? 1 : 0, CancellationToken.None),
            nameof(Gesture) => () => ApplyControlAsync(RazerApBleControl.Gesture, Gesture ? 1 : 0, CancellationToken.None),
            nameof(AudioSourceIndex) => () => ApplyControlAsync(RazerApBleControl.AudioSource, AudioSourceIndex, CancellationToken.None),
            _ => (Func<Task>?)null,
        };
        if (operation is null) return;
        _eqReadback.Invalidate();
        var key = property is nameof(AncModeIndex) or nameof(AncLevel) ? "anc" : property;
        _pendingWrites[key] = operation;
        _autoApplyCancellation?.Cancel();
        _autoApplyCancellation?.Dispose();
        _autoApplyCancellation = new CancellationTokenSource();
        _ = FlushAutoApplyAsync(_autoApplyCancellation.Token);
    }

    private async Task FlushAutoApplyAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(300, token);
            var writes = _pendingWrites.Values.ToArray();
            _pendingWrites.Clear();
            foreach (var write in writes)
            {
                if (_disposed) return;
                await write();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { SetError(exception.Message); }
    }
}
