using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Windows.UI;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Device-list row for a paired AudioAWKittyBLE headset.</summary>
public sealed class RazerAwBleHeadsetRowViewModel(RazerBleDevice device)
    : INotifyPropertyChanged, IDeviceBatteryRow
{
    private int? _batteryPercent;
    public string BatteryText => _batteryPercent is { } value ? $"{value}%" : string.Empty;
    public bool IsBatteryAvailable => _batteryPercent is not null;
    public event PropertyChangedEventHandler? PropertyChanged;

    public RazerBleDevice Device { get; } = device;
    public string Name => string.IsNullOrWhiteSpace(Device.Name) ? "Razer Audio BLE" : Device.Name;
    public string Identity => Device.ProductId == 0 ? "BLE" : $"BLE · 1532:{Device.ProductId:X4}";
    public string IconGlyph => "\uE7F6";
    public DeviceCategory HardwareCategory => DeviceCategory.Headset;
    public string Status => AppStrings.Text("BlackSharkStatusConnected");

    /// <summary>Last value the headset page read, reused by the tray without reconnecting.</summary>
    public int? BatteryPercent => _batteryPercent;
    internal DateTimeOffset BatteryReadAt { get; private set; }

    /// <summary>A failed read keeps the last value so the card does not blink on a timeout.</summary>
    internal void SetBatteryPercent(int? percent)
    {
        if (percent is not null) BatteryReadAt = DateTimeOffset.UtcNow;
        if (percent is null || percent == _batteryPercent)
        {
            return;
        }

        _batteryPercent = percent;
        PropertyChanged?.Invoke(this, new(nameof(IsBatteryAvailable)));
        PropertyChanged?.Invoke(this, new(nameof(BatteryText)));
        PropertyChanged?.Invoke(this, new(nameof(BatteryPercent)));
    }

    public void RefreshLocalization() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>
/// Battery and audio controls for the AudioAWKittyBLE headsets. Known Kitty
/// controls stay visible when a read fails; refresh retries the read before editing.
/// </summary>
public sealed partial class RazerAwBleHeadsetViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly (byte Value, string Key)[] EqPresets =
    [
        (0, "AwBleHeadsetEqDefault"),
        (1, "AwBleHeadsetEqAmplified"),
        (2, "AwBleHeadsetEqVocal"),
        (3, "AwBleHeadsetEqBass"),
        (4, "AwBleHeadsetEqClarity"),
        (255, "AwBleHeadsetEqCustom1"),
    ];

    private static readonly (byte Value, string Key)[] MicEqPresets =
    [
        (0, "AwBleHeadsetMicEqDefault"),
        (1, "AwBleHeadsetMicEqBoost"),
        (2, "AwBleHeadsetMicEqBroadcast"),
        (3, "AwBleHeadsetMicEqConference"),
        (255, "AwBleHeadsetMicEqCustom"),
    ];

    private static readonly int[] CustomEqFrequencies =
        RazerAwBleProtocol.CustomEqFrequencies;

    private static readonly int[] MicCustomEqFrequencies =
        RazerAwBleProtocol.MicCustomEqFrequencies;

    private static readonly (RazerAwChromaEffect Value, string Key)[] ChromaEffects =
    [
        (RazerAwChromaEffect.Off, "AwBleHeadsetChromaOff"),
        (RazerAwChromaEffect.Static, "AwBleHeadsetChromaStatic"),
        (RazerAwChromaEffect.Breathing, "AwBleHeadsetChromaBreathing"),
        (RazerAwChromaEffect.Spectrum, "AwBleHeadsetChromaSpectrum"),
        (RazerAwChromaEffect.AudioMeter, "AwBleHeadsetChromaAudioMeter"),
    ];

    private readonly Func<CancellationToken, Task<RazerAwBleHeadsetService?>> _connect;
    private readonly RazerBleDevice _device;
    private RazerAwBleHeadsetService? _service;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);

    internal async Task<int?> ReadBatteryForOverlayAsync(CancellationToken cancellationToken)
    {
        if (!await _sessionGate.WaitAsync(0, cancellationToken)) return null;
        try
        {
            return _disposed || IsBusy || _service is null ? null
                : (await _service.ReadBatteryAsync(cancellationToken)).HeadsetPercent;
        }
        finally { _sessionGate.Release(); }
    }
    private bool _disposed;
    private bool _isBusy;
    private string _batteryText = "--";
    private int? _batteryPercent;
    private string _statusText = string.Empty;
    private string _operationStatusText = string.Empty;
    private string _errorText = string.Empty;
    private double _volume;
    private double _sidetone;
    private bool _gameMode;
    private int _selectedEqPresetIndex = -1;
    private bool _customEqEnabled;
    private int _selectedAutoPowerOffIndex;
    private bool _dnd;
    private double _chromaBrightness;
    private int _selectedChromaEffectIndex = -1;
    private Color _chromaPrimaryColor = Color.FromArgb(255, 0, 255, 0);
    private Color _chromaSecondaryColor = Color.FromArgb(255, 0, 0, 255);
    private double _bassLevel;
    private double _hapticsLevel;
    private int _selectedMicEqPresetIndex;
    private bool _micCustomEqEnabled;
    private string _firmwareText = "—";
    private string _serialText = "—";
    private string _connectionText = "—";
    private string _chargingText = "—";
    private Visibility _controlsVisibility = Visibility.Collapsed;
    private Visibility _volumeVisibility = Visibility.Collapsed;
    private Visibility _sidetoneVisibility = Visibility.Collapsed;
    private Visibility _gameModeVisibility = Visibility.Collapsed;
    private Visibility _eqPresetVisibility = Visibility.Collapsed;
    private Visibility _autoPowerOffVisibility = Visibility.Collapsed;
    private Visibility _dndVisibility = Visibility.Collapsed;
    private Visibility _chromaBrightnessVisibility = Visibility.Collapsed;
    private Visibility _chromaEffectVisibility = Visibility.Collapsed;
    private Visibility _chromaPrimaryColorVisibility = Visibility.Collapsed;
    private Visibility _chromaSecondaryColorVisibility = Visibility.Collapsed;
    private Visibility _bassVisibility = Visibility.Collapsed;
    private Visibility _hapticsVisibility = Visibility.Collapsed;
    private Visibility _micEqVisibility = Visibility.Collapsed;
    private Visibility _micCustomEqVisibility = Visibility.Collapsed;
    private Visibility _customEqVisibility = Visibility.Collapsed;
    private Visibility _firmwareVisibility = Visibility.Collapsed;
    private Visibility _serialVisibility = Visibility.Collapsed;
    private Visibility _connectionVisibility = Visibility.Collapsed;
    private Visibility _chargingVisibility = Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public RazerBleDevice Device => _device;
    public string Name => string.IsNullOrWhiteSpace(_device.Name) ? "Razer Audio BLE" : _device.Name;
    public string Identity => "BLE";
    public string BatteryText => _batteryText;
    public int? BatteryPercent => _batteryPercent;
    public string StatusText => _statusText;
    public string OperationStatusText
    {
        get => _operationStatusText;
        private set => SetField(ref _operationStatusText, value);
    }
    public string ErrorText => _errorText;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool IsBusy => _isBusy;
    internal bool IsDisposed => _disposed;
    public bool CanRefresh => !_disposed && !_isBusy;
    public bool CanEdit => CanRefresh && _service is not null;
    public bool CanApply => CanEdit;
    public bool CanApplyEqPreset => CanApply && _hasEqPreset && SelectedEqPresetIndex >= 0;
    public bool CanApplyCustomEq => CanApplyEqPreset && _hasCustomEq && CustomEqBands.Count == RazerAwBleProtocol.CustomEqBandCount;

    public IReadOnlyList<string> EqPresetOptions =>
        EqPresets.Select(preset => AppStrings.Text(preset.Key)).ToArray();

    public double Volume
    {
        get => _volume;
        set
        {
            if (SetField(ref _volume, Math.Clamp(value, 0d, 100d)))
            {
                OnPropertyChanged(nameof(VolumeText));
            }
        }
    }

    public string VolumeText => AppStrings.FormatText("AwBleHeadsetPercent", (int)Math.Round(Volume));

    public double Sidetone
    {
        get => _sidetone;
        set
        {
            if (SetField(ref _sidetone, Math.Clamp(value, 0d, 100d)))
            {
                OnPropertyChanged(nameof(SidetoneText));
            }
        }
    }

    public string SidetoneText => AppStrings.FormatText("AwBleHeadsetPercent", (int)Math.Round(Sidetone));

    public bool GameMode
    {
        get => _gameMode;
        set => SetField(ref _gameMode, value);
    }

    public int SelectedEqPresetIndex
    {
        get => _selectedEqPresetIndex;
        set
        {
            if (SetField(ref _selectedEqPresetIndex, Math.Clamp(value, -1, EqPresets.Length - 1)))
                OnPropertyChanged(nameof(CanApplyEqPreset));
        }
    }

    public IReadOnlyList<string> AutoPowerOffOptions =>
        RazerAwBleProtocol.AutoPowerOffMinuteOptions
            .Select(minutes => minutes == 0
                ? AppStrings.Text("AwBleHeadsetAutoPowerOffOff")
                : AppStrings.FormatText("AwBleHeadsetAutoPowerOffMinutes", minutes))
            .ToArray();

    public int SelectedAutoPowerOffIndex
    {
        get => _selectedAutoPowerOffIndex;
        set => SetField(
            ref _selectedAutoPowerOffIndex,
            Math.Clamp(value, 0, RazerAwBleProtocol.AutoPowerOffMinuteOptions.Length - 1));
    }

    public bool Dnd
    {
        get => _dnd;
        set => SetField(ref _dnd, value);
    }

    public bool CustomEqEnabled
    {
        get => _customEqEnabled;
        set => SetField(ref _customEqEnabled, value);
    }

    public double BassLevel
    {
        get => _bassLevel;
        set
        {
            if (SetField(ref _bassLevel, Math.Clamp(value, 0d, 100d)))
            {
                OnPropertyChanged(nameof(BassLevelText));
            }
        }
    }

    public string BassLevelText =>
        AppStrings.FormatText("AwBleHeadsetPercent", (int)Math.Round(BassLevel));

    public double HapticsLevel
    {
        get => _hapticsLevel;
        set
        {
            if (SetField(
                    ref _hapticsLevel,
                    Math.Clamp(value, RazerAwBleProtocol.HapticsMinLevel, RazerAwBleProtocol.HapticsMaxLevel)))
            {
                OnPropertyChanged(nameof(HapticsLevelText));
            }
        }
    }

    public string HapticsLevelText =>
        AppStrings.FormatText("AwBleHeadsetHapticsValue", (int)Math.Round(HapticsLevel));

    public IReadOnlyList<string> MicEqPresetOptions =>
        MicEqPresets.Select(preset => AppStrings.Text(preset.Key)).ToArray();

    public int SelectedMicEqPresetIndex
    {
        get => _selectedMicEqPresetIndex;
        set => SetField(ref _selectedMicEqPresetIndex, Math.Clamp(value, 0, MicEqPresets.Length - 1));
    }

    public bool MicCustomEqEnabled
    {
        get => _micCustomEqEnabled;
        set => SetField(ref _micCustomEqEnabled, value);
    }

    public ObservableCollection<RazerAwBleEqBandViewModel> CustomEqBands { get; } = [];

    public ObservableCollection<RazerAwBleEqBandViewModel> MicCustomEqBands { get; } = [];

    public string FirmwareText
    {
        get => _firmwareText;
        private set => SetField(ref _firmwareText, value);
    }

    public string SerialText
    {
        get => _serialText;
        private set => SetField(ref _serialText, value);
    }

    public string ConnectionText
    {
        get => _connectionText;
        private set => SetField(ref _connectionText, value);
    }

    public string ChargingText
    {
        get => _chargingText;
        private set => SetField(ref _chargingText, value);
    }

    public Visibility ControlsVisibility
    {
        get => _controlsVisibility;
        private set => SetVisibility(ref _controlsVisibility, value, nameof(ControlsVisibility));
    }

    public Visibility VolumeVisibility
    {
        get => _volumeVisibility;
        private set => SetVisibility(ref _volumeVisibility, value, nameof(VolumeVisibility));
    }

    public Visibility SidetoneVisibility
    {
        get => _sidetoneVisibility;
        private set => SetVisibility(ref _sidetoneVisibility, value, nameof(SidetoneVisibility));
    }

    public Visibility GameModeVisibility
    {
        get => _gameModeVisibility;
        private set => SetVisibility(ref _gameModeVisibility, value, nameof(GameModeVisibility));
    }

    public Visibility EqPresetVisibility
    {
        get => _eqPresetVisibility;
        private set => SetVisibility(ref _eqPresetVisibility, value, nameof(EqPresetVisibility));
    }

    public Visibility AutoPowerOffVisibility
    {
        get => _autoPowerOffVisibility;
        private set => SetVisibility(ref _autoPowerOffVisibility, value, nameof(AutoPowerOffVisibility));
    }

    public Visibility DndVisibility
    {
        get => _dndVisibility;
        private set => SetVisibility(ref _dndVisibility, value, nameof(DndVisibility));
    }

    public Visibility BassVisibility
    {
        get => _bassVisibility;
        private set => SetVisibility(ref _bassVisibility, value, nameof(BassVisibility));
    }

    public Visibility HapticsVisibility
    {
        get => _hapticsVisibility;
        private set => SetVisibility(ref _hapticsVisibility, value, nameof(HapticsVisibility));
    }

    public Visibility MicEqVisibility
    {
        get => _micEqVisibility;
        private set => SetVisibility(ref _micEqVisibility, value, nameof(MicEqVisibility));
    }

    public Visibility MicCustomEqVisibility
    {
        get => _micCustomEqVisibility;
        private set => SetVisibility(ref _micCustomEqVisibility, value, nameof(MicCustomEqVisibility));
    }

    public Visibility CustomEqVisibility
    {
        get => _customEqVisibility;
        private set => SetVisibility(ref _customEqVisibility, value, nameof(CustomEqVisibility));
    }

    public Visibility FirmwareVisibility
    {
        get => _firmwareVisibility;
        private set => SetVisibility(ref _firmwareVisibility, value, nameof(FirmwareVisibility));
    }

    public Visibility SerialVisibility
    {
        get => _serialVisibility;
        private set => SetVisibility(ref _serialVisibility, value, nameof(SerialVisibility));
    }

    public Visibility ConnectionVisibility
    {
        get => _connectionVisibility;
        private set => SetVisibility(ref _connectionVisibility, value, nameof(ConnectionVisibility));
    }

    public Visibility ChargingVisibility
    {
        get => _chargingVisibility;
        private set => SetVisibility(ref _chargingVisibility, value, nameof(ChargingVisibility));
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        _isBusy = true;
        _eqReadback.Invalidate();
        _batteryPercent = null;
        _batteryText = "--";
        _statusText = string.Empty;
        OnPropertyChanged(nameof(BatteryText));
        OnPropertyChanged(nameof(BatteryPercent));
        OnPropertyChanged(nameof(StatusText));
        NotifyBusy();
        OperationStatusText = string.Empty;
        var entered = false;
        try
        {
            await _sessionGate.WaitAsync(cancellationToken);
            entered = true;
            if (_disposed) return;
            _service?.Dispose();
            _service = null;
            _service = await _connect(cancellationToken);
            if (_disposed) return;
            if (_service is null)
            {
                SetError(AppStrings.FormatText("AwBleHeadsetErrorRead", "not connected"));
                HideControls();
                return;
            }

            SetError(string.Empty);
            try
            {
                var state = await _service.ReadBatteryAsync(cancellationToken);
                if (_disposed) return;
                _batteryPercent = state.HeadsetPercent;
                _batteryText = FormatBattery(state);
                _statusText = AppStrings.FormatText("AwBleHeadsetStatusRead", _batteryText);
                OnPropertyChanged(nameof(BatteryText));
                OnPropertyChanged(nameof(BatteryPercent));
                OnPropertyChanged(nameof(StatusText));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                SetError(AppStrings.FormatText("RazerHeadsetReadFailedDetail", exception.Message));
            }

            await LoadInfoAsync(cancellationToken);
            if (_disposed) return;
            await ApplyPersistedProfileCoreAsync(PowerSourceKind.Unknown, cancellationToken);
            await LoadControlsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (entered)
            {
                _service?.Dispose();
                _service = null;
                HideControls();
            }
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _service?.Dispose();
            _service = null;
            HideControls();
            SetError(AppStrings.FormatText("AwBleHeadsetErrorRead", exception.Message));
        }
        finally
        {
            if (entered) _sessionGate.Release();
            _isBusy = false;
            NotifyBusy();
        }
    }

    [ProfileSetting("headset.volume", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyVolumeAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditVolume,
            service => service.SetVolumeAsync((int)Math.Round(Volume), cancellationToken),
            applied => Volume = applied,
            PersistVolumeAsync,
            ct => _service!.ReadVolumeAsync(ct),
            (value, ct) => _service!.SetVolumeAsync(value, ct));

    [ProfileSetting("headset.sidetone", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplySidetoneAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditSidetone,
            service => service.SetSidetoneAsync((int)Math.Round(Sidetone), cancellationToken),
            applied => Sidetone = applied,
            PersistSidetoneAsync,
            ct => _service!.ReadSidetoneAsync(ct),
            (value, ct) => _service!.SetSidetoneAsync(value, ct));

    [ProfileSetting("headset.game-mode", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyGameModeAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditGameMode,
            service => service.SetGameModeAsync(GameMode, cancellationToken),
            applied => GameMode = applied,
            PersistGameModeAsync,
            ct => _service!.ReadGameModeAsync(ct),
            (value, ct) => _service!.SetGameModeAsync(value, ct));

    [ProfileSetting("headset.eq-preset", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyEqPresetAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedEqPresetIndex < 0) return Task.CompletedTask;
        var preset = EqPresets[Math.Clamp(SelectedEqPresetIndex, 0, EqPresets.Length - 1)].Value;
        return RunWriteAsync(
            CanApplyEqPreset,
            service => service.SetEqPresetAsync(preset, cancellationToken),
            applied =>
            {
                SelectedEqPresetIndex = IndexOfPreset(applied);
                CustomEqEnabled = RazerAwBleProtocol.IsCustomEqPreset(applied);
                _eqReadback.AcceptPreset(EqDraftPreset);
            },
            PersistEqPresetAsync,
            ct => _service!.ReadEqPresetAsync(ct),
            (value, ct) => _service!.SetEqPresetAsync(value, ct));
    }

    [ProfileSetting("headset.auto-power-off", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyAutoPowerOffAsync(CancellationToken cancellationToken = default)
    {
        var minutes = RazerAwBleProtocol.AutoPowerOffMinuteOptions[SelectedAutoPowerOffIndex];
        return RunWriteAsync(
            CanEditAutoPowerOff,
            service => service.SetAutoPowerOffMinutesAsync(minutes, cancellationToken),
            applied => SelectedAutoPowerOffIndex = Array.IndexOf(
                RazerAwBleProtocol.AutoPowerOffMinuteOptions, applied),
            PersistAutoPowerOffAsync,
            ct => _service!.ReadAutoPowerOffMinutesAsync(ct),
            (value, ct) => _service!.SetAutoPowerOffMinutesAsync(value, ct));
    }

    [ProfileSetting("headset.dnd", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyDndAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditDnd,
            service => service.SetDndAsync(Dnd, cancellationToken),
            applied => Dnd = applied,
            PersistDndAsync,
            ct => _service!.ReadDndAsync(ct),
            (value, ct) => _service!.SetDndAsync(value, ct));

    [ProfileSetting("headset.bass", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyBassAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditBass,
            service => service.SetBassAsync((int)Math.Round(BassLevel), cancellationToken),
            applied => BassLevel = applied,
            PersistBassAsync,
            ct => _service!.ReadBassAsync(ct),
            (value, ct) => _service!.SetBassAsync(value, ct));

    [ProfileSetting("headset.haptics", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyHapticsAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            CanEditHaptics,
            service => service.SetHapticsAsync((int)Math.Round(HapticsLevel), cancellationToken),
            applied => HapticsLevel = applied,
            PersistHapticsAsync,
            ct => _service!.ReadHapticsAsync(ct),
            (value, ct) => _service!.SetHapticsAsync(value, ct));

    [ProfileSetting("headset.mic-eq-preset", DeviceCategory.Headset, powerScoped: true)]
    public Task ApplyMicEqPresetAsync(CancellationToken cancellationToken = default)
    {
        var preset = MicEqPresets[
            Math.Clamp(SelectedMicEqPresetIndex, 0, MicEqPresets.Length - 1)].Value;
        return RunWriteAsync(
            CanApplyMicEq,
            service => service.SetMicEqPresetAsync(preset, cancellationToken),
            applied =>
            {
                SelectedMicEqPresetIndex = IndexOfMicPreset(applied);
                MicCustomEqEnabled = applied == RazerAwBleProtocol.CustomEqPreset;
            },
            PersistMicEqPresetAsync,
            ct => _service!.ReadMicEqPresetAsync(ct),
            (value, ct) => _service!.SetMicEqPresetAsync(value, ct));
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _eqReadback.Invalidate();
        await _sessionGate.WaitAsync();
        try
        {
            _service?.Dispose();
            _service = null;
        }
        finally { _sessionGate.Release(); }
        NotifyBusy();
    }

    private static async Task<RazerAwBleHeadsetService?> ConnectAsync(
        RazerBleDevice device,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RazerAwBleHeadsetService.ConnectAsync(device.Id, diagnostic, cancellationToken)
                ;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            diagnostic?.Invoke($"aw ble connect failed: {exception.Message}");
            return null;
        }
    }

    private static string FormatBattery(RazerAwBatteryState state) =>
        state.HeadsetPercent is { } level ? $"{level}%" :
        state.RightEarbudPercent is { } right && state.LeftEarbudPercent is { } left
            ? AppStrings.FormatText("AwBleHeadsetEarbudBattery", right, left)
            : "--";

    private void SetError(string error)
    {
        _errorText = error;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    private void NotifyBusy()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanApplyEqPreset));
        OnPropertyChanged(nameof(CanApplyCustomEq));
        OnPropertyChanged(nameof(CanApplyChromaEffect));
        OnPropertyChanged(nameof(CanEditVolume));
        OnPropertyChanged(nameof(CanEditSidetone));
        OnPropertyChanged(nameof(CanEditGameMode));
        OnPropertyChanged(nameof(CanEditAutoPowerOff));
        OnPropertyChanged(nameof(CanEditDnd));
        OnPropertyChanged(nameof(CanEditChromaBrightness));
        OnPropertyChanged(nameof(CanEditBass));
        OnPropertyChanged(nameof(CanEditHaptics));
        OnPropertyChanged(nameof(CanApplyMicEq));
        OnPropertyChanged(nameof(CanApplyMicCustomEq));
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            TimeoutException or System.Runtime.InteropServices.COMException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void SetVisibility(ref Visibility field, Visibility value, string propertyName)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}
