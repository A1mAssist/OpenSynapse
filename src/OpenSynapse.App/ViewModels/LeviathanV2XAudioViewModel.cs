using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class LeviathanV2XEqBandViewModel : IEqualizerBand
{
    private double _level;

    public LeviathanV2XEqBandViewModel(int frequency)
    {
        Label = frequency >= 1_000 ? $"{frequency / 1_000d:0.#} kHz" : $"{frequency} Hz";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Label { get; }
    public string LevelText => $"{Math.Round(Level):+0;-0;0} dB";
    public double Minimum => -LeviathanV2XProtocol.EqDecibelRange;
    public double Maximum => LeviathanV2XProtocol.EqDecibelRange;
    public double Step => 2;
    public bool Decibels => true;

    public double Level
    {
        get => _level;
        set
        {
            var normalized = double.IsFinite(value)
                ? Math.Clamp(value, Minimum, Maximum)
                : 0;
            if (Math.Abs(_level - normalized) < 0.01)
            {
                return;
            }

            _level = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelText)));
        }
    }
}

public sealed class LeviathanV2XAudioViewModel : INotifyPropertyChanged
{
    private static readonly (LeviathanV2XEqPreset Preset, string LabelKey)[] Presets =
    [
        (LeviathanV2XEqPreset.Default, "LeviathanPresetDefault"),
        (LeviathanV2XEqPreset.Game, "LeviathanPresetGame"),
        (LeviathanV2XEqPreset.Music, "LeviathanPresetMusic"),
        (LeviathanV2XEqPreset.Movie, "LeviathanPresetMovie"),
        (LeviathanV2XEqPreset.Treble, "LeviathanPresetTreble"),
        (LeviathanV2XEqPreset.Custom, "LeviathanPresetCustom"),
    ];

    private readonly LeviathanV2XAudioService _service;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly DeviceDescriptor _device;
    private readonly string _key;
    private readonly Func<PowerSourceKind>? _power;
    private readonly Func<MachineSettings>? _getMachine;
    private readonly Func<CancellationToken, Task<bool>>? _saveMachine;
    private readonly DeviceOperationGate _gate;
    private LeviathanV2XAudioState? _confirmed;
    private bool _isBusy;
    private bool _hasState;
    private bool _hasEqPreset, _hasEqBands, _hasBass, _hasAutoSleep;
    private bool _autoSleepEnabled;
    private string _errorText = string.Empty;
    private string _partialReadText = string.Empty;
    private string _operationStatusText = string.Empty;
    private int _selectedEqPresetIndex;
    private double _bassLevel = 1;
    private LeviathanV2XInputSource? _inputSource;
    private LeviathanV2XAudioIoStatus? _audioIo;

    public LeviathanV2XAudioViewModel(
        LeviathanV2XAudioService service,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null)
        : this(service, getProfile, saveProfile, LeviathanV2XAudioProfileApplier.CreateDescriptor(),
            null, null, null, null) { }

    internal LeviathanV2XAudioViewModel(
        LeviathanV2XAudioService service, Func<ProfileDocument>? getProfile,
        Func<CancellationToken, Task<bool>>? saveProfile, DeviceDescriptor device, Func<PowerSourceKind>? power,
        Func<MachineSettings>? getMachine, Func<CancellationToken, Task<bool>>? saveMachine, DeviceOperationGate? gate)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        _device = device;
        _key = ProfileResolver.GetDeviceKey(device);
        _power = power;
        _getMachine = getMachine;
        _saveMachine = saveMachine;
        _gate = gate ?? new();
        foreach (var frequency in LeviathanV2XProtocol.EqBandFrequencies)
        {
            EqBands.Add(new LeviathanV2XEqBandViewModel(frequency));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<LeviathanV2XEqBandViewModel> EqBands { get; } = new();
    public IReadOnlyList<string> EqPresetOptions => Presets.Select(item => AppStrings.Text(item.LabelKey)).ToArray();
    public int SelectedEqPresetIndex
    {
        get => _selectedEqPresetIndex;
        set => SetField(ref _selectedEqPresetIndex, Math.Clamp(value, 0, Presets.Length - 1));
    }

    public double BassLevel
    {
        get => _bassLevel;
        set
        {
            var normalized = double.IsFinite(value) ? Math.Clamp(value, 1, 7) : 1;
            if (!SetField(ref _bassLevel, normalized))
            {
                return;
            }

            OnPropertyChanged(nameof(BassText));
        }
    }

    public string BassText => $"{Math.Round(BassLevel)} / 7";
    public string InputSourceText =>
        $"{AppStrings.Text("LeviathanInputSourceLabel")}: {FormatInputSource(_inputSource)}";
    public string AudioIoText =>
        $"{AppStrings.Text("LeviathanAudioIoLabel")}: USB {FormatPresent(_audioIo?.Usb)} · AUX {FormatPresent(_audioIo?.AuxIn)} · {AppStrings.Text("LeviathanOptical")} {FormatPresent(_audioIo?.Optical)} · {AppStrings.Text("LeviathanBluetooth")} {FormatPresent(_audioIo?.Bluetooth)}";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditEqPreset));
            OnPropertyChanged(nameof(CanEditEqBands));
            OnPropertyChanged(nameof(CanEditBass));
            OnPropertyChanged(nameof(CanEditAutoSleep));
            OnPropertyChanged(nameof(CanRefresh));
        }
    }

    public bool HasState
    {
        get => _hasState;
        private set
        {
            if (!SetField(ref _hasState, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditAutoSleep));
        }
    }

    public bool CanRefresh => !IsBusy;
    public bool CanEdit => !IsBusy && HasState;
    public bool CanEditEqPreset => CanEdit && _hasEqPreset;
    public bool CanEditEqBands => CanEdit && _hasEqBands;
    public bool CanEditBass => CanEdit && _hasBass;
    public bool CanEditAutoSleep => CanEdit && _hasAutoSleep;
    public bool HasAutoSleep => _hasAutoSleep;
    public bool AutoSleepEnabled
    {
        get => _autoSleepEnabled;
        set => SetField(ref _autoSleepEnabled, value);
    }
    public string ErrorText { get => _errorText; private set => SetField(ref _errorText, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string PartialReadText
    {
        get => _partialReadText;
        private set
        {
            if (SetField(ref _partialReadText, value))
            {
                OnPropertyChanged(nameof(HasPartialRead));
            }
        }
    }
    public bool HasPartialRead => !string.IsNullOrWhiteSpace(PartialReadText);
    public string OperationStatusText
    {
        get => _operationStatusText;
        private set => SetField(ref _operationStatusText, value);
    }

    // Discovery and profile changes already run the applier. Only an explicit refresh should retry it.
    internal Task ReadStateAsync(CancellationToken token) => LoadCoreAsync(null, token);

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        ApplyPersistedProfileAsync(_power?.Invoke() ?? PowerSourceKind.Unknown, cancellationToken);

    [NotProfileScoped]
    public Task ApplyPersistedProfileAsync(PowerSourceKind powerSource, CancellationToken cancellationToken = default) =>
        LoadCoreAsync(powerSource, cancellationToken);

    private async Task LoadCoreAsync(PowerSourceKind? replay, CancellationToken token)
    {
        if (!BeginOperation()) return;
        try
        {
            if (!await _gate.TryEnterAsync(token)) return;
            try
            {
                ApplyState(new(null, null, null, null, null, []));
                ProfileDeviceApplyResult? result = null;
                if (replay is { } power && _getProfile?.Invoke() is { } document)
                {
                    if (!IsExcluded(document))
                        result = await LeviathanV2XAudioProfileApplier.ApplyAsync(_service, document, _device, power, token);
                    else if (_getMachine?.Invoke().LeviathanV2XAudio.GetValueOrDefault(_key) is { } manual)
                        result = await LeviathanV2XAudioProfileApplier.ApplySettingsAsync(_service, _device.Id, manual,
                            defaultSleepOff: false, token);
                }
                ApplyReadResult(await _service.ReadStateAsync(token));
                if (HasState && result?.Status == ProfileDeviceApplyStatus.Failed)
                    ErrorText = AppStrings.Text("LeviathanWriteFailed");
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (LeviathanV2XAudioService.IsExpectedException(exception))
        {
            _service.Log($"read failed: {exception.Message}");
            HasState = false;
            PartialReadText = string.Empty;
            ErrorText = AppStrings.Text("LeviathanReadFailed");
        }
        finally { IsBusy = false; }
    }

    [ProfileSetting(LeviathanV2XAudioProfileApplier.PresetKey, DeviceCategory.Speaker)]
    public Task ApplyEqPresetAsync(CancellationToken cancellationToken = default) => CanEditEqPreset
        ? RunWriteAsync(new(EqPreset: Presets[SelectedEqPresetIndex].Preset.ToString()), cancellationToken)
        : Task.CompletedTask;

    [ProfileSetting(LeviathanV2XAudioProfileApplier.BassKey, DeviceCategory.Speaker)]
    public Task ApplyBassAsync(CancellationToken cancellationToken = default) => CanEditBass
        ? RunWriteAsync(new(Bass: (int)Math.Round(BassLevel)), cancellationToken)
        : Task.CompletedTask;

    [ProfileSetting(LeviathanV2XAudioProfileApplier.BandsKey, DeviceCategory.Speaker)]
    public Task ApplyEqBandsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditEqBands) return Task.CompletedTask;
        var bands = EqBands.Select((band, index) => (Key: index.ToString(),
            Level: (int)LeviathanV2XProtocol.EqDecibelsToLevel((int)Math.Round(band.Level))))
            .ToDictionary(item => item.Key, item => item.Level);
        return RunWriteAsync(new(nameof(LeviathanV2XEqPreset.Custom), bands), cancellationToken);
    }

    [ProfileSetting(LeviathanV2XAudioProfileApplier.AutoSleepKey, DeviceCategory.Speaker)]
    public Task ApplyAutoSleepAsync(CancellationToken cancellationToken = default) => CanEditAutoSleep
        ? RunWriteAsync(new(AutoSleepEnabled: AutoSleepEnabled), cancellationToken)
        : Task.CompletedTask;

    private bool IsExcluded(ProfileDocument document) =>
        ProfileDeviceBindings.IsExcluded(document.Profiles[document.ActiveProfileName], _key);

    private void ApplyReadResult(LeviathanV2XAudioState state)
    {
        ApplyState(state);
        var hasErrors = state.Errors.Count > 0;
        PartialReadText = hasErrors && HasState
            ? AppStrings.Text("LeviathanPartialRead")
            : string.Empty;
        ErrorText = hasErrors && !HasState
            ? AppStrings.Text("LeviathanReadFailed")
            : string.Empty;
    }

    private async Task<bool> SaveAsync(ProfileDocument document, LeviathanV2XPreferences edit, CancellationToken token)
    {
        if (!IsExcluded(document))
        {
            // The profile store replaces its device dictionaries during normalization. Rebind before each edit.
            var live = DeviceProfileSelection.For(document, document.ActiveProfileName);
            return await HeadsetProfilePersistence.SaveAsync(live, _saveProfile, _key, settings =>
            {
                settings.EqPreset = edit.EqPreset ?? settings.EqPreset;
                settings.EqBands = edit.EqBands ?? settings.EqBands;
                settings.Bass = edit.Bass ?? settings.Bass;
                settings.AutoSleepEnabled = edit.AutoSleepEnabled ?? settings.AutoSleepEnabled;
            }, token);
        }

        if (_getMachine?.Invoke() is not { } machine || _saveMachine is null) return false;
        var previous = machine.LeviathanV2XAudio.GetValueOrDefault(_key);
        var updated = new LeviathanV2XPreferences(edit.EqPreset ?? previous?.EqPreset, edit.EqBands ?? previous?.EqBands,
            edit.Bass ?? previous?.Bass, edit.AutoSleepEnabled ?? previous?.AutoSleepEnabled);
        machine.LeviathanV2XAudio[_key] = updated;
        var saved = false;
        try
        {
            saved = await _saveMachine(token);
            return saved;
        }
        finally
        {
            if (!saved && ReferenceEquals(machine.LeviathanV2XAudio.GetValueOrDefault(_key), updated))
            {
                if (previous is null) machine.LeviathanV2XAudio.Remove(_key);
                else machine.LeviathanV2XAudio[_key] = previous;
            }
        }
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(string.Empty);
    }

    private void ApplyState(LeviathanV2XAudioState state)
    {
        var previous = _confirmed;
        _confirmed = state;
        _hasEqPreset = state.EqPreset is { } readPreset && Array.Exists(Presets, item => item.Preset == readPreset);
        _hasEqBands = state.EqBands is { Count: LeviathanV2XProtocol.EqBandCount };
        _hasBass = state.BassLevel is not null;
        _hasAutoSleep = state.AutoSleepEnabled is not null;
        HasState = state.EqPreset is not null ||
            state.EqBands is not null ||
            state.BassLevel is not null ||
            state.InputSource is not null ||
            state.IoStatus is not null ||
            state.AutoSleepEnabled is not null;
        ShowEqualizer(state);
        // An EQ readback must not discard pending edits on the other two controls.
        if (state.BassLevel is int bass && (previous?.BassLevel is null || previous.BassLevel == BassLevel))
            BassLevel = bass;
        if (state.AutoSleepEnabled is bool autoSleep &&
            (previous?.AutoSleepEnabled is null || previous.AutoSleepEnabled == AutoSleepEnabled))
            AutoSleepEnabled = autoSleep;

        _inputSource = state.InputSource;
        _audioIo = state.IoStatus;
        OnPropertyChanged(nameof(InputSourceText));
        OnPropertyChanged(nameof(AudioIoText));
        OnPropertyChanged(nameof(CanEditEqPreset));
        OnPropertyChanged(nameof(CanEditEqBands));
        OnPropertyChanged(nameof(CanEditBass));
        OnPropertyChanged(nameof(HasAutoSleep));
        OnPropertyChanged(nameof(CanEditAutoSleep));
    }

    private void ShowEqualizer(LeviathanV2XAudioState state)
    {
        if (state.EqPreset is { } preset)
        {
            var index = Array.FindIndex(Presets, item => item.Preset == preset);
            if (index >= 0)
            {
                SelectedEqPresetIndex = index;
            }
        }

        var presetBands = state.EqPreset is { } activePreset
            ? LeviathanV2XProtocol.GetPresetEqDecibels(activePreset)
            : null;
        if (presetBands is { Count: LeviathanV2XProtocol.EqBandCount })
        {
            for (var index = 0; index < presetBands.Count; index++)
            {
                EqBands[index].Level = presetBands[index];
            }
        }
        else if (state.EqBands is { Count: LeviathanV2XProtocol.EqBandCount } bands)
        {
            for (var index = 0; index < bands.Count; index++)
            {
                EqBands[index].Level = LeviathanV2XProtocol.EqLevelToDecibels(bands[index]);
            }
        }
    }

    private async Task RunWriteAsync(LeviathanV2XPreferences edit, CancellationToken token)
    {
        if (!BeginOperation()) return;
        var applied = false;
        var saved = false;
        try
        {
            var requested = _getProfile?.Invoke();
            var target = requested?.Profiles[requested.ActiveProfileName];
            if (!await _gate.TryEnterAsync(token)) return;
            try
            {
                var document = _getProfile?.Invoke();
                if (!ReferenceEquals(target, document?.Profiles[document.ActiveProfileName]))
                {
                    ErrorText = AppStrings.Text("SettingAutoApplyCancelled");
                    return;
                }
                if (document is not null && edit is { EqPreset: nameof(LeviathanV2XEqPreset.Custom), EqBands: null })
                {
                    var previous = IsExcluded(document)
                        ? _getMachine?.Invoke().LeviathanV2XAudio.GetValueOrDefault(_key)
                        : LeviathanV2XAudioProfileApplier.Resolve(document, _power?.Invoke() ?? PowerSourceKind.Unknown, _key);
                    edit = edit with { EqBands = previous?.EqBands };
                }
                var result = await LeviathanV2XAudioProfileApplier.ApplySettingsAsync(_service, _device.Id, edit,
                    defaultSleepOff: false, token);
                if (result.Status != ProfileDeviceApplyStatus.Applied)
                {
                    ErrorText = AppStrings.Text("LeviathanWriteFailed");
                    return;
                }
                applied = true;
                if (edit.EqPreset is null && _confirmed is { } state)
                    _confirmed = state with { BassLevel = edit.Bass ?? state.BassLevel,
                        AutoSleepEnabled = edit.AutoSleepEnabled ?? state.AutoSleepEnabled };
                saved = document is null || await SaveAsync(document, edit, token);
                if (edit.EqPreset is not null)
                    ApplyReadResult(await _service.ReadStateAsync(token));
                if (!saved)
                {
                    _service.Log("settings applied but storage rejected the save");
                    ErrorText = AppStrings.Text("LeviathanSaveFailed");
                }
                else if (!HasError) OperationStatusText = AppStrings.Text("LeviathanSaved");
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (LeviathanV2XAudioService.IsExpectedException(exception))
        {
            var failure = !applied ? "LeviathanWriteFailed" : !saved ? "LeviathanSaveFailed" : "LeviathanReadFailed";
            _service.Log($"{failure}: {exception.Message}");
            ErrorText = AppStrings.Text(failure);
        }
        finally
        {
            if (!applied && _confirmed is { } state)
            {
                // Only roll back the control whose hardware operation failed.
                if (edit.EqPreset is not null) ShowEqualizer(state);
                if (edit.Bass is not null && state.BassLevel is int bass) BassLevel = bass;
                if (edit.AutoSleepEnabled is not null && state.AutoSleepEnabled is bool enabled) AutoSleepEnabled = enabled;
            }
            IsBusy = false;
        }
    }

    private bool BeginOperation()
    {
        if (IsBusy)
        {
            return false;
        }

        ErrorText = string.Empty;
        OperationStatusText = string.Empty;
        IsBusy = true;
        return true;
    }

    private static string FormatInputSource(LeviathanV2XInputSource? source) => source switch
    {
        LeviathanV2XInputSource.Usb => "USB",
        LeviathanV2XInputSource.Bluetooth => AppStrings.Text("LeviathanBluetooth"),
        LeviathanV2XInputSource.Optical => AppStrings.Text("LeviathanOptical"),
        LeviathanV2XInputSource.Aux => "AUX",
        LeviathanV2XInputSource.None => "--",
        _ => "--",
    };

    private static string FormatPresent(bool? present) => present switch
    {
        true => "✓",
        false => "—",
        _ => "--",
    };

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        if (propertyName == nameof(ErrorText))
        {
            OnPropertyChanged(nameof(HasError));
        }

        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
