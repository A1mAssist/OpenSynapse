using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerApBleHeadsetViewModel
{
    private byte[] _micPresets = [];
    private int _selectedMicEqPresetIndex = -1;
    private byte _eqGroup, _micEqGroup;
    public ObservableCollection<RazerApBleEqBandViewModel> CustomEqBands { get; } = [];
    public ObservableCollection<RazerApBleEqBandViewModel> MicCustomEqBands { get; } = [];
    public IReadOnlyList<string> MicEqPresetOptions => _micPresets.Select(RazerApBleFamilyCatalog.PresetName).ToArray();
    public int SelectedMicEqPresetIndex
    {
        get => _selectedMicEqPresetIndex;
        set { if (value >= 0 && value < _micPresets.Length) SetField(ref _selectedMicEqPresetIndex, value); }
    }
    public Visibility CustomEqVisibility => Visible(CustomEqBands.Count == 10 && EqPresets.Any(item => item.Value == 31));
    public Visibility MicEqVisibility => Visible(_lastState?.MicEqPreset is not null);
    public Visibility MicCustomEqVisibility => Visible(MicCustomEqBands.Count == 10 && _micPresets.Contains((byte)63));

    private void ApplyEqualizerState(RazerApBleState state)
    {
        _eqGroup = state.EqGroup;
        _micEqGroup = state.MicEqGroup;
        if (state.EqPreset is { } preset)
        {
            if (!EqPresets.Any(item => item.Value == preset))
                EqPresets = [.. EqPresets, (preset, RazerApBleFamilyCatalog.PresetName(preset))];
            _selectedEqPresetIndex = Array.FindIndex(EqPresets, item => item.Value == preset);
        }
        if (state.MicEqPreset is { } micPreset)
        {
            if (!_micPresets.Contains(micPreset)) _micPresets = [.. _micPresets, micPreset];
            _selectedMicEqPresetIndex = Array.IndexOf(_micPresets, micPreset);
        }
        RebuildBands(CustomEqBands, state.EqBands, nameof(CustomEqBands));
        RebuildBands(MicCustomEqBands, state.MicEqBands, nameof(MicCustomEqBands));
        _eqReadback.Accept(SelectedEqPresetIndex.ToString(), CustomEqBands.Select(band => band.Level));
    }

    private void RebuildBands(ObservableCollection<RazerApBleEqBandViewModel> target, byte[]? raw, string property)
    {
        foreach (var band in target) band.PropertyChanged -= OnEqBandChanged;
        target.Clear();
        if (raw is not { Length: 10 } || _family is RazerApBleFamily.Unknown or RazerApBleFamily.Legacy) return;
        int[] levels;
        try { levels = raw.Select(RazerApBleProtocol.DecodeEqLevel).ToArray(); }
        catch (InvalidDataException exception) { _diagnostic?.Invoke(exception.Message); return; }
        for (var index = 0; index < levels.Length; index++)
        {
            var band = new RazerApBleEqBandViewModel(index, levels[index], property);
            band.PropertyChanged += OnEqBandChanged;
            target.Add(band);
        }
    }

    private void OnEqBandChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RazerApBleEqBandViewModel.Level) && sender is RazerApBleEqBandViewModel band)
            QueueAutoApply(band.OwnerProperty);
    }

    public Task ApplyCustomEqAsync(CancellationToken token = default) => ApplyEqualizerAsync(false, true, token);
    public Task ApplyMicEqAsync(CancellationToken token = default) => ApplyEqualizerAsync(true, false, token);
    public Task ApplyMicCustomEqAsync(CancellationToken token = default) => ApplyEqualizerAsync(true, true, token);

    private Task ApplyEqualizerAsync(bool microphone, bool custom, CancellationToken token)
    {
        var type = microphone ? RazerApBleAudioDeviceType.Microphone : RazerApBleAudioDeviceType.Speaker;
        var selected = microphone ? SelectedMicEqPresetIndex : SelectedEqPresetIndex;
        if (selected < 0 || (microphone ? selected >= _micPresets.Length : selected >= EqPresets.Length)) return Task.CompletedTask;
        var preset = custom ? (microphone ? (byte)63 : (byte)31) : microphone ? _micPresets[selected] : EqPresets[selected].Value;
        var presets = microphone ? RazerApBleFamilyCatalog.MicrophonePresets(_family) : RazerApBleFamilyCatalog.SpeakerPresets(_family);
        if (!presets.Contains(preset)) return Task.CompletedTask;
        var bands = microphone ? MicCustomEqBands : CustomEqBands;
        custom |= preset == (microphone ? 63 : 31);
        if (custom && bands.Count != 10) return Task.CompletedTask;
        var requested = custom ? bands.Select(band => RazerApBleProtocol.EncodeEqLevel((int)Math.Round(band.Level))).ToArray() : null;
        var group = microphone ? _micEqGroup : _eqGroup;
        return WriteAsync(async service =>
        {
            var document = _getProfile?.Invoke();
            var profileName = document?.ActiveProfileName;
            var previous = await service.ReadEqualizerAsync(type, custom, token);
            if (requested is not null) await service.SetCustomEqAsync(requested, type, group, token);
            else await service.SetEqPresetAsync(preset, type, group, token);
            try
            {
                await PersistAsync(document, profileName, settings =>
                {
                    if (microphone) settings.MicEqPreset = preset.ToString(CultureInfo.InvariantCulture);
                    else settings.EqPreset = preset.ToString(CultureInfo.InvariantCulture);
                    if (requested is null) return;
                    var saved = requested.Select((value, index) => (value, index)).ToDictionary(
                        item => item.index.ToString(CultureInfo.InvariantCulture), item => RazerApBleProtocol.DecodeEqLevel(item.value));
                    if (microphone) settings.MicEqBands = saved;
                    else settings.EqBands = saved;
                }, token);
            }
            catch (Exception failure)
            {
                try
                {
                    if (previous.Bands is not null) await service.SetCustomEqAsync(previous.Bands, type, previous.Group, CancellationToken.None);
                    await service.SetEqPresetAsync(previous.Preset, type, previous.Group, CancellationToken.None);
                }
                catch (Exception rollback) { throw new IOException("Profile save failed; EQ recovery also failed.", new AggregateException(failure, rollback)); }
                throw;
            }
            _applyingState = true;
            if (microphone) SelectedMicEqPresetIndex = Array.IndexOf(_micPresets, preset);
            else SelectedEqPresetIndex = Array.FindIndex(EqPresets, item => item.Value == preset);
            _applyingState = false;
            _eqReadback.Accept(SelectedEqPresetIndex.ToString(), CustomEqBands.Select(band => band.Level));
        }, token);
    }
}

public sealed class RazerApBleEqBandViewModel(int index, int level, string ownerProperty) : IEqualizerBand
{
    private double _level = level;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string OwnerProperty { get; } = ownerProperty;
    public string Label => $"{index + 1}";
    public double Minimum => 0;
    public double Maximum => 12;
    public double Step => 1;
    public bool Decibels => false;
    public double Level
    {
        get => _level;
        set
        {
            if (!double.IsFinite(value)) return;
            value = Math.Clamp(Math.Round(value), Minimum, Maximum);
            if (value == _level) return;
            _level = value;
            PropertyChanged?.Invoke(this, new(nameof(Level)));
            PropertyChanged?.Invoke(this, new(nameof(LevelText)));
        }
    }
    public string LevelText => $"{Level - 6:+0;-0;0}";
}
