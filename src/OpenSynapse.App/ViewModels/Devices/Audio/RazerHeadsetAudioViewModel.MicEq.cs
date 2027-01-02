using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private bool _hasMicEqBands;

    public ObservableCollection<RazerHeadsetEqBandViewModel> MicEqBands { get; } = new();

    public Visibility MicEqBandsVisibility =>
        _hasMicEqBands ? Visibility.Visible : Visibility.Collapsed;

    [ProfileSetting("headset.mic.eq-bands", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicEqBandsAsync(CancellationToken cancellationToken = default)
    {
        if ((!IsValkyrie && !IsGip && _thxState is null) ||
            MicEqBands.Count != (IsGip ? RazerGipHeadsetProtocol.EqBandCount(_connection.ProductId) : 10))
        {
            return;
        }

        var previous = ConfirmedAudioValue(HeadsetAudioSetting.MicEqBands,
            MicEqBands.Select(band => band.Level).ToArray());
        var previousPreset = _gipMicPreset;
        var levels = MicEqBands.Select(band => band.Level).ToArray();
        var settingsBefore = ResolveHeadsetProfileSettings();
        var stored = (Bands: settingsBefore?.MicEqBands, Tenths: settingsBefore?.MicEqBandsTenths, Preset: settingsBefore?.MicEqPreset);
        if (!await RunWriteCoreAsync(token => WriteMicEqAsync(null, levels, token), cancellationToken))
        {
            return;
        }

        await SaveHeadsetSettingAsync(
            settings => { settings.MicEqBands = ToBandMap(levels); settings.MicEqBandsTenths = IsGip ? ToBandMap(levels.Select(v => v * 10)) : null;
                if (IsGip && _gipMicPreset is { } presetValue) settings.MicEqPreset = presetValue.ToString("X2"); },
            settings => { settings.MicEqBands = stored.Bands; settings.MicEqBandsTenths = stored.Tenths;
                if (IsGip) settings.MicEqPreset = stored.Preset; },
            () =>
            {
                for (var index = 0; index < previous.Length && index < MicEqBands.Count; index++)
                {
                    MicEqBands[index].Level = previous[index];
                }
            },
            async token =>
            {
                await WriteMicEqAsync(previousPreset, previous, token);
            },
            cancellationToken);
    }

    private void ApplyMicEqBands(RazerHeadsetAudioState state)
    {
        if (state.MicBands is not { Count: 5 or 10 } bands)
        {
            return;
        }

        var (min, max, step) = IsGip ? RazerGipHeadsetProtocol.MicEqRange(_connection.ProductId) : (-12d, 12d, 1d);
        MicEqBands.Clear();
        for (var index = 0; index < bands.Count; index++)
        {
            MicEqBands.Add(new RazerHeadsetEqBandViewModel(
                bands.Count == 5 ? AppStrings.Text(FiveBandLabelKeys[index]) : $"{RazerHeadsetAudioProtocol.TenBandFrequencies[index]} Hz",
                min,
                max,
                step,
                decibels: true)
            {
                Level = IsGip ? RazerGipHeadsetProtocol.DecodeMicEqBand(_connection.ProductId, bands[index]) : FromFirmwareBand(bands[index]),
            });
        }

        _hasMicEqBands = true;
        OnPropertyChanged(nameof(MicEqBandsVisibility));
        if (IsGip && state.GipMicPreset is { } preset) SelectGipMicPreset(preset);
    }

    private void ApplyThxMicEqBands(IReadOnlyList<ThxAudioBand> bands)
    {
        if (MicEqBands.Count == bands.Count)
        {
            for (var index = 0; index < bands.Count; index++)
            {
                MicEqBands[index].Level = bands[index].GainDb;
            }
        }
        else
        {
            MicEqBands.Clear();
            foreach (var band in bands)
            {
                MicEqBands.Add(new RazerHeadsetEqBandViewModel(
                    $"{band.FrequencyHertz} Hz",
                    -12d,
                    12d,
                    1d,
                    decibels: true)
                {
                    Level = band.GainDb,
                });
            }
        }

        _hasMicEqBands = true;
        OnPropertyChanged(nameof(MicEqBandsVisibility));
        ConfirmAudioSetting(
            HeadsetAudioSetting.MicEqBands,
            MicEqBands.Select(band => band.Level).ToArray());
    }

    private async Task WriteMicEqAsync(byte? preset, double[]? levels, CancellationToken token)
    {
        if (IsGip)
        {
            await using var service = OpenGipService();
            await service.SetMicEqualizerAsync(preset,
                levels?.Select(value => RazerGipHeadsetProtocol.EncodeMicEqBand(_connection.ProductId, value)).ToArray(), token);
            var actual = await service.ReadMicEqualizerAsync(token);
            ApplyMicEqBands(new RazerHeadsetAudioState(null, null, null, null, null, null, null, null, null, null, null, null, [])
            { MicBands = actual.Bands, GipMicPreset = actual.Preset });
        }
        else if (IsValkyrie)
        {
            await using var service = OpenValkyrieService();
            await service.SetMicBandsAsync(levels!.Select(ToFirmwareBand).ToArray(), token);
        }
        else
        {
            var status = await ThxController.SetCaptureGainsAsync(
                ThxAudioEndpoint.Headphones,
                levels!,
                token);
            if (status.Availability != ThxAudioAvailability.Available ||
                status.State is not { CanEdit: true, CaptureEqualizerEnabled: true } state)
            {
                throw new IOException(
                    $"The THX microphone equalizer did not accept the change ({status.Error ?? "no state"}).");
            }
            ApplyThxState(state);
        }
    }

    private byte? _gipMicPreset;
    private int _selectedGipMicPresetIndex = -1;
    public int SelectedGipMicPresetIndex { get => _selectedGipMicPresetIndex; set => SetField(ref _selectedGipMicPresetIndex, value); }
    public ObservableCollection<string> GipMicPresetOptions { get; } = new();
    public Visibility GipMicPresetVisibility => IsGip && _gipMicPreset.HasValue ? Visibility.Visible : Visibility.Collapsed;

    private void SelectGipMicPreset(byte preset)
    {
        _gipMicPreset = preset;
        var presets = RazerGipHeadsetProtocol.MicEqPresets(_connection.ProductId);
        GipMicPresetOptions.Clear();
        foreach (var id in presets)
            GipMicPresetOptions.Add(AppStrings.Text(id switch {
                0 or 0x20 => "XboxMicPresetNormal", 1 => "XboxMicBoost", 2 or 0x22 => "XboxMicPresetBroadcast",
                3 => "XboxMicPresetConference", 0x23 => "XboxMicPresetEsports",
                0x21 => _connection.ProductId == 0x0A50 ? "XboxMicBoost" : "XboxMicPresetFlat", _ => "RazerHeadsetPresetCustom" }));
        SelectedGipMicPresetIndex = Array.IndexOf(presets, preset);
        ConfirmAudioSetting(HeadsetAudioSetting.GipMicPreset, SelectedGipMicPresetIndex);
        OnPropertyChanged(nameof(GipMicPresetVisibility));
    }

    private async Task ApplyGipMicPresetAsync(CancellationToken token)
    {
        var presets = RazerGipHeadsetProtocol.MicEqPresets(_connection.ProductId);
        if (SelectedGipMicPresetIndex < 0 || SelectedGipMicPresetIndex >= presets.Length) return;
        var requested = presets[SelectedGipMicPresetIndex];
        var previous = _gipMicPreset;
        if (!await RunWriteCoreAsync(ct => WriteMicEqAsync(requested, null, ct), token)) return;
        await SaveHeadsetSettingAsync(s => s.MicEqPreset = requested.ToString("X2"),
            s => s.MicEqPreset = previous?.ToString("X2"),
            () => { if (previous.HasValue) SelectGipMicPreset(previous.Value); },
            ct => WriteMicEqAsync(previous, null, ct), token);
        ConfirmAudioSetting(HeadsetAudioSetting.MicEqBands, MicEqBands.Select(b => b.Level).ToArray());
    }
}
