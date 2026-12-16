using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BlackSharkHeadsetViewModel
{
    private static readonly byte[] MicEqPresetIds =
    [
        BlackSharkV3ProProtocol.MicPresetDefault,
        BlackSharkV3ProProtocol.MicPresetFlat,
        BlackSharkV3ProProtocol.MicPresetBroadcast,
        BlackSharkV3ProProtocol.MicPresetEsports,
        BlackSharkV3ProProtocol.MicPresetCustom,
    ];

    private static readonly string[] MicEqPresetKeys =
    [
        "BlackSharkMicPresetDefault",
        "BlackSharkMicPresetFlat",
        "BlackSharkMicPresetBroadcast",
        "BlackSharkMicPresetEsports",
        "BlackSharkMicPresetCustom",
    ];

    private static readonly BlackSharkHyperSpeedMode[] HyperSpeedModes =
        [BlackSharkHyperSpeedMode.Range, BlackSharkHyperSpeedMode.UltraLowLatency];

    private bool _hasMicEq;
    private int _selectedMicEqPresetIndex;
    private byte _currentMicEqPreset = BlackSharkV3ProProtocol.MicPresetBroadcast;
    private int[] _micHardwareBands = new int[BlackSharkV3ProProtocol.MicEqBandCount];
    private int[] _micDraftBands = new int[BlackSharkV3ProProtocol.MicEqBandCount];
    private bool _hasHyperSpeed;
    private int _selectedHyperSpeedIndex;
    private BlackSharkHyperSpeedMode _currentHyperSpeedMode = BlackSharkHyperSpeedMode.Range;

    internal bool SupportsMicEq => BlackSharkV3ProProtocol.SupportsMicEq(_connection.ProductId);
    internal bool SupportsHyperSpeed => BlackSharkV3ProProtocol.SupportsHyperSpeedMode(_connection.ProductId);

    public Visibility MicEqVisibility => _hasMicEq ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MicEqCurveVisibility => _hasMicEq ? Visibility.Visible : Visibility.Collapsed;
    public bool CanEditMicEq => !IsBusy && _hasMicEq;
    public bool CanEditMicEqBands => CanEditMicEq && _selectedMicEqPresetIndex == 4;
    public IReadOnlyList<string> MicEqPresetOptions => MicEqPresetKeys.Select(AppStrings.Text).ToArray();
    public IReadOnlyList<RazerHeadsetEqBandViewModel> MicEqBands { get; private set; } = [];

    public int SelectedMicEqPresetIndex
    {
        get => _selectedMicEqPresetIndex;
        set
        {
            if (value < 0 || value >= MicEqPresetIds.Length || value == _selectedMicEqPresetIndex) return;
            if (_selectedMicEqPresetIndex == 4)
            {
                _micDraftBands = MicEqBands.Select(band => checked((int)Math.Round(band.Level))).ToArray();
            }

            _selectedMicEqPresetIndex = value;
            ShowMicEqBands(CurrentDraftMicEqLevels());
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEditMicEqBands));
        }
    }

    public Visibility HyperSpeedVisibility => _hasHyperSpeed ? Visibility.Visible : Visibility.Collapsed;
    public bool CanEditHyperSpeed => !IsBusy && _hasHyperSpeed;
    public IReadOnlyList<string> HyperSpeedOptions =>
    [
        AppStrings.Text("BlackSharkHyperSpeedRange"),
        AppStrings.Text("BlackSharkHyperSpeedUltraLowLatency"),
    ];

    public int SelectedHyperSpeedIndex
    {
        get => _selectedHyperSpeedIndex;
        set
        {
            var normalized = Math.Clamp(value, 0, HyperSpeedModes.Length - 1);
            if (_selectedHyperSpeedIndex == normalized) return;
            _selectedHyperSpeedIndex = normalized;
            OnPropertyChanged();
        }
    }

    internal void ApplyMicEqState(BlackSharkHeadsetState state)
    {
        var present = state.MicEqPreset is byte preset && state.MicEqBands is { Length: BlackSharkV3ProProtocol.MicEqBandCount } bands &&
            BlackSharkV3ProProtocol.IsKnownMicPreset(preset) &&
            bands.All(level => level is >= -BlackSharkV3ProProtocol.MicEqMaxGain and <= BlackSharkV3ProProtocol.MicEqMaxGain);
        if (_hasMicEq && !present)
        {
            AddReadError(AppStrings.Text("BlackSharkMicEqTitle"));
        }
        _hasMicEq |= present;
        if (!present)
        {
            OnPropertyChanged(nameof(MicEqVisibility));
            OnPropertyChanged(nameof(MicEqCurveVisibility));
            OnPropertyChanged(nameof(CanEditMicEq));
            OnPropertyChanged(nameof(CanEditMicEqBands));
            return;
        }

        var presetValue = state.MicEqPreset!.Value;
        _micHardwareBands = state.MicEqBands!.ToArray();
        _micDraftBands = _micHardwareBands.ToArray();
        var index = Array.IndexOf(MicEqPresetIds, presetValue);
        _selectedMicEqPresetIndex = index >= 0 ? index : 4;
        _currentMicEqPreset = presetValue;
        ShowMicEqBands(CurrentDraftMicEqLevels());
        OnPropertyChanged(nameof(MicEqVisibility));
        OnPropertyChanged(nameof(MicEqCurveVisibility));
        OnPropertyChanged(nameof(CanEditMicEq));
        OnPropertyChanged(nameof(CanEditMicEqBands));
        OnPropertyChanged(nameof(SelectedMicEqPresetIndex));
    }

    private int[] CurrentDraftMicEqLevels()
    {
        var preset = MicEqPresetIds[_selectedMicEqPresetIndex];
        return preset == BlackSharkV3ProProtocol.MicPresetCustom
            ? _micDraftBands.ToArray()
            : BlackSharkV3ProProtocol.GetNativeMicPresetLevels(preset);
    }

    private void ShowMicEqBands(int[] levels)
    {
        MicEqBands = levels.Select((db, band) =>
            new RazerHeadsetEqBandViewModel(RazerHeadsetAudioProtocol.TenBandFrequencies[band],
                -BlackSharkMicEqualizerSettings.MaxGain, BlackSharkMicEqualizerSettings.MaxGain, 1, true)
            {
                Level = db,
            }).ToArray();
        OnPropertyChanged(nameof(MicEqBands));
        OnPropertyChanged(nameof(CanEditMicEqBands));
    }

    [ProfileSetting("headset.mic-eq", OpenSynapse.Core.Devices.DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyMicEqAsync(CancellationToken token = default)
    {
        if (!CanEditMicEq) return;
        if (_selectedMicEqPresetIndex == 4)
        {
            _micDraftBands = MicEqBands.Select(band => checked((int)Math.Round(band.Level))).ToArray();
        }

        var preset = MicEqPresetIds[_selectedMicEqPresetIndex];
        var levels = CurrentDraftMicEqLevels();
        var desired = new BlackSharkMicEqualizerSettings { Preset = preset, Levels = levels };
        desired.Validate();
        var previous = new BlackSharkMicEqualizerSettings
        {
            Preset = _currentMicEqPreset,
            Levels = _micHardwareBands.ToArray(),
        };
        await RunWriteAsync(async (service, ct) =>
        {
            var actual = await service.SetMicEqualizerAsync(desired, ct);
            if (!await PersistHeadsetAsync(headset => headset.BlackSharkMicEq = new BlackSharkMicEqualizerSettings
                {
                    Preset = actual.Preset,
                    Levels = actual.Levels.ToArray(),
                }, ct))
            {
                await service.SetMicEqualizerAsync(previous, CancellationToken.None);
                ApplyMicEqUi(previous.Preset, previous.Levels);
                throw new InvalidOperationException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            ApplyMicEqUi(actual.Preset, actual.Levels);
        }, token);
    }

    private void ApplyMicEqUi(byte preset, int[] levels)
    {
        _currentMicEqPreset = preset;
        _micHardwareBands = levels.ToArray();
        _micDraftBands = levels.ToArray();
        var index = Array.IndexOf(MicEqPresetIds, preset);
        _selectedMicEqPresetIndex = index >= 0 ? index : 4;
        ShowMicEqBands(CurrentDraftMicEqLevels());
        OnPropertyChanged(nameof(SelectedMicEqPresetIndex));
    }

    internal void ApplyHyperSpeedState(BlackSharkHeadsetState state)
    {
        var present = state.HyperSpeedMode is { } mode && Enum.IsDefined(mode);
        if (_hasHyperSpeed && !present)
        {
            AddReadError(AppStrings.Text("BlackSharkHyperSpeedTitle"));
        }
        _hasHyperSpeed |= present;
        if (present)
        {
            _currentHyperSpeedMode = state.HyperSpeedMode!.Value;
            _selectedHyperSpeedIndex = Array.IndexOf(HyperSpeedModes, _currentHyperSpeedMode);
            OnPropertyChanged(nameof(SelectedHyperSpeedIndex));
        }

        OnPropertyChanged(nameof(HyperSpeedVisibility));
        OnPropertyChanged(nameof(CanEditHyperSpeed));
    }

    [ProfileSetting("headset.hyper-speed", OpenSynapse.Core.Devices.DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyHyperSpeedAsync(CancellationToken token = default) =>
        !CanEditHyperSpeed ? Task.CompletedTask : RunWriteAsync(async (service, ct) =>
        {
            var previous = _currentHyperSpeedMode;
            var desired = HyperSpeedModes[_selectedHyperSpeedIndex];
            var actual = await service.SetHyperSpeedModeAsync(desired, ct);
            if (!await PersistHeadsetAsync(headset => headset.HyperSpeedMode = (int)actual, ct))
            {
                await service.SetHyperSpeedModeAsync(previous, CancellationToken.None);
                _selectedHyperSpeedIndex = Array.IndexOf(HyperSpeedModes, previous);
                OnPropertyChanged(nameof(SelectedHyperSpeedIndex));
                throw new InvalidOperationException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            _currentHyperSpeedMode = actual;
            _selectedHyperSpeedIndex = Array.IndexOf(HyperSpeedModes, actual);
            OnPropertyChanged(nameof(SelectedHyperSpeedIndex));
        }, token);

    private void NotifyMicEqEditAvailability()
    {
        OnPropertyChanged(nameof(CanEditMicEq));
        OnPropertyChanged(nameof(CanEditMicEqBands));
        OnPropertyChanged(nameof(CanEditHyperSpeed));
    }
}
