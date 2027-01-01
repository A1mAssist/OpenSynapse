using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Resource lookup with a readable fallback for the optional IoT/ASRock panel.
/// The shared Resources.resw files are owned by the main integration pass; once
/// the listed keys are present, the normal AppStrings lookup supplies all eight
/// languages without changing this view model.
/// </summary>
internal static class RazerIotText
{
    public static string Get(string key, string fallback)
    {
        var value = AppStrings.Text(key);
        return string.IsNullOrEmpty(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    public static string Format(string key, string fallback, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key, fallback), args);
}

public sealed class RazerIotDeviceRowViewModel : INotifyPropertyChanged
{
    private enum IotRowStatus
    {
        NotConnected,
        Connecting,
        Connected,
        ProbeFailed,
    }

    private bool _isConnected;
    private bool _isConnecting;
    private bool _hasCapabilities;
    private IotRowStatus _status = IotRowStatus.NotConnected;
    private string _errorText = string.Empty;
    private string _firmwareVersion = "—";
    private string _serialNumber = "—";
    private double _brightnessPercent;
    private int _appliedBrightnessPercent;
    private int _selectedEffectIndex;
    private int _red = 255;
    private int _green;
    private int _blue;
    private RazerIotRegionInfo? _region;
    private IReadOnlyList<byte> _effectIds = [];
    private RazerIotEffectState? _currentEffect;

    internal RazerIotDeviceRowViewModel(RazerIotDevice device)
    {
        Device = device;
        Name = device.DisplayName;
        ProductName = device.Product.Name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RazerIotDevice Device { get; }
    public string Name { get; }
    public string ProductName { get; }
    public ushort ProductId => Device.ProductId;
    public string IdentityKey => Device.IdentityKey;
    public string DeviceKey => RazerIotProfileStore.IotDeviceKey(ProductId, IdentityKey);
    public string Host => Device.Host;
    public string ProductAndHost => $"{ProductName} · {Host}";
    public string StatusText => _status switch
    {
        IotRowStatus.Connecting => RazerIotText.Get("RazerIotStatusConnecting", "Connecting…"),
        IotRowStatus.Connected => RazerIotText.Get("RazerIotConnected", "Connected"),
        IotRowStatus.ProbeFailed => RazerIotText.Get("RazerIotStatusProbeFailed", "Connection failed"),
        _ => RazerIotText.Get("RazerIotNotConnected", "Not connected"),
    };
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value)) OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!SetField(ref _isConnected, value)) return;
            OnPropertyChanged(nameof(CanConnect));
            OnPropertyChanged(nameof(CanDisconnect));
        }
    }
    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (!SetField(ref _isConnecting, value)) return;
            OnPropertyChanged(nameof(CanConnect));
            OnPropertyChanged(nameof(CanDisconnect));
        }
    }
    public bool CanConnect => !IsConnected && !IsConnecting;
    public bool CanDisconnect => IsConnected && !IsConnecting;
    public bool HasCapabilities
    {
        get => _hasCapabilities;
        private set => SetField(ref _hasCapabilities, value);
    }
    public string FirmwareVersion { get => _firmwareVersion; private set => SetField(ref _firmwareVersion, value); }
    public string SerialNumber { get => _serialNumber; private set => SetField(ref _serialNumber, value); }
    public string RegionText => Region is null ? "—" : $"0x{Region.RegionId:X2}";
    public string UpdateRateText => Region is null ? "—" : $"{Region.UpdateRate} Hz";
    public ObservableCollection<string> EffectOptions { get; } = [];
    public double BrightnessPercent
    {
        get => _brightnessPercent;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
            if (SetField(ref _brightnessPercent, clamped)) OnPropertyChanged(nameof(BrightnessText));
        }
    }
    public string BrightnessText => $"{Math.Round(_brightnessPercent, MidpointRounding.AwayFromZero):0}%";
    public int SelectedEffectIndex
    {
        get => _selectedEffectIndex;
        set
        {
            if (value < 0 || EffectOptions.Count == 0) value = 0;
            else if (value >= EffectOptions.Count) value = EffectOptions.Count - 1;
            if (SetField(ref _selectedEffectIndex, value))
                OnPropertyChanged(nameof(SelectedEffectId));
        }
    }
    public byte SelectedEffectId =>
        _effectIds.Count == 0 ? (byte)0 : _effectIds[Math.Clamp(_selectedEffectIndex, 0, _effectIds.Count - 1)];
    public IReadOnlyList<byte> EffectIds => _effectIds;
    public int Red
    {
        get => _red;
        set => SetColorField(ref _red, Math.Clamp(value, 0, 255));
    }
    public int Green
    {
        get => _green;
        set => SetColorField(ref _green, Math.Clamp(value, 0, 255));
    }
    public int Blue
    {
        get => _blue;
        set => SetColorField(ref _blue, Math.Clamp(value, 0, 255));
    }
    public string ColorHex => $"#{_red:X2}{_green:X2}{_blue:X2}";

    public string ConnectText => RazerIotText.Get("RazerIotConnect", "Connect");
    public string DisconnectText => RazerIotText.Get("RazerIotDisconnect", "Disconnect");
    public string ApplyText => RazerIotText.Get("RazerIotApply", "Apply lighting");
    public string FirmwareLabel => RazerIotText.Get("RazerIotFirmware", "Firmware");
    public string SerialLabel => RazerIotText.Get("RazerIotSerial", "Serial number");
    public string RegionLabel => RazerIotText.Get("RazerIotRegion", "Region");
    public string UpdateRateLabel => RazerIotText.Get("RazerIotUpdateRate", "Update rate");
    public string BrightnessLabel => RazerIotText.Get("RazerIotBrightness", "Brightness");
    public string EffectLabel => RazerIotText.Get("RazerIotEffect", "Effect");
    public string ColorLabel => RazerIotText.Get("RazerIotColor", "Color");

    internal RazerIotRegionInfo? Region
    {
        get => _region;
        private set
        {
            _region = value;
            OnPropertyChanged(nameof(RegionText));
            OnPropertyChanged(nameof(UpdateRateText));
        }
    }
    internal RazerIotEffectState? CurrentEffect
    {
        get => _currentEffect;
        private set => _currentEffect = value;
    }
    internal int CurrentBrightnessPercent => _appliedBrightnessPercent;

    internal void BeginConnect()
    {
        IsConnecting = true;
        ErrorText = string.Empty;
        _status = IotRowStatus.Connecting;
        OnPropertyChanged(nameof(StatusText));
    }

    internal void SetConnected(bool connected)
    {
        IsConnecting = false;
        IsConnected = connected;
        if (!connected) HasCapabilities = false;
        _status = connected ? IotRowStatus.Connected : IotRowStatus.NotConnected;
        OnPropertyChanged(nameof(StatusText));
    }

    internal void SetProbeFailure(string error)
    {
        IsConnecting = false;
        IsConnected = false;
        HasCapabilities = false;
        ErrorText = error;
        _status = IotRowStatus.ProbeFailed;
        OnPropertyChanged(nameof(StatusText));
    }

    internal void SetError(string error) => ErrorText = error;
    internal void ClearError() => ErrorText = string.Empty;

    internal void RefreshLocalization()
    {
        ReplaceEffectOptions(_effectIds.Select(EffectName));
        OnPropertyChanged(string.Empty);
    }

    internal void SetDetails(
        RazerIotRegionInfo region,
        IReadOnlyList<byte> effectIds,
        int brightnessPercent,
        RazerIotEffectState effect,
        string firmware,
        string serial)
    {
        Region = region;
        var ids = effectIds.ToList();
        if (effect.EffectId is { } current && !ids.Contains(current)) ids.Add(current);
        _effectIds = ids;
        ReplaceEffectOptions(ids.Select(EffectName));
        CurrentEffect = effect;
        _appliedBrightnessPercent = Math.Clamp(brightnessPercent, 0, 100);
        _brightnessPercent = _appliedBrightnessPercent;
        _selectedEffectIndex = ids.Count == 0 ? 0 : Math.Max(0, ids.IndexOf(effect.EffectId));
        SetEditableColor(effect);
        _firmwareVersion = string.IsNullOrWhiteSpace(firmware) ? "—" : firmware;
        _serialNumber = string.IsNullOrWhiteSpace(serial) ? "—" : serial;
        _hasCapabilities = true;
        OnPropertyChanged(string.Empty);
    }

    internal void SetApplied(RazerIotEffectState effect, int brightnessPercent)
    {
        CurrentEffect = effect;
        _appliedBrightnessPercent = Math.Clamp(brightnessPercent, 0, 100);
        _brightnessPercent = _appliedBrightnessPercent;
        _selectedEffectIndex = _effectIds.Count == 0
            ? 0
            : Math.Max(0, IndexOf(_effectIds, effect.EffectId));
        SetEditableColor(effect);
        OnPropertyChanged(string.Empty);
    }

    private void SetEditableColor(RazerIotEffectState effect)
    {
        _red = effect.Colors.Count > 0 ? effect.Colors[0] : 255;
        _green = effect.Colors.Count > 1 ? effect.Colors[1] : 0;
        _blue = effect.Colors.Count > 2 ? effect.Colors[2] : 0;
    }

    private static int IndexOf(IReadOnlyList<byte> values, byte value)
    {
        for (var index = 0; index < values.Count; index++)
            if (values[index] == value) return index;
        return -1;
    }

    private void ReplaceEffectOptions(IEnumerable<string> names)
    {
        var next = names.ToArray();
        if (EffectOptions.Count == next.Length)
        {
            for (var index = 0; index < next.Length; index++)
            {
                if (!string.Equals(EffectOptions[index], next[index], StringComparison.Ordinal))
                    EffectOptions[index] = next[index];
            }
            return;
        }

        EffectOptions.Clear();
        foreach (var name in next) EffectOptions.Add(name);
    }

    private static string EffectName(byte effectId) => effectId switch
    {
        0 => RazerIotText.Get("RazerLightingEffectOff", "Off"),
        1 => RazerIotText.Get("RazerLightingEffectStatic", "Static"),
        2 => RazerIotText.Get("RazerLightingEffectBreathing", "Breathing"),
        3 => RazerIotText.Get("RazerLightingEffectSpectrum", "Spectrum"),
        4 => RazerIotText.Get("RazerLightingEffectWave", "Wave"),
        7 => RazerIotText.Get("RazerIotEffectStarlight", "Starlight"),
        8 => RazerIotText.Get("RazerIotEffectCustomFrame", "Custom frame"),
        9 => RazerIotText.Get("RazerLightingEffectFire", "Fire"),
        10 => RazerIotText.Get("RazerLightingEffectAudioMeter", "Audio meter"),
        12 => RazerIotText.Get("RazerLightingEffectWheel", "Wheel"),
        _ => RazerIotText.Format("RazerIotEffectUnknown", "Effect 0x{0:X2}", effectId),
    };

    private void SetColorField(ref int field, int value, [CallerMemberName] string? propertyName = null)
    {
        if (!SetField(ref field, value, propertyName)) return;
        OnPropertyChanged(nameof(ColorHex));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}

public sealed class RazerASRockChannelViewModel : INotifyPropertyChanged
{
    private double _brightnessPercent = 100;
    private int _selectedEffectIndex = 1;
    private double _speed = 100;
    private int _red = 255;
    private int _green;
    private int _blue;
    private string _statusKey = "RazerIotAsRockReadyForEdit";
    private string _errorText = string.Empty;
    private RazerASRockChannelSettings _applied = new()
    {
        BrightnessPercent = 100,
        ChromaEffectId = 1,
        Red = 255,
        Green = 0,
        Blue = 0,
        Speed = 100,
    };

    internal RazerASRockChannelViewModel(RazerASRockChannel channel)
    {
        Channel = channel;
        LedCount = RazerASRockProtocol.MaxLedCount(channel);
        ReplaceEffectOptions(RazerIotWorkspace.AsRockEffectNames());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RazerASRockChannel Channel { get; }
    public string Name => RazerIotWorkspace.AsRockChannelName(Channel);
    public string DisplayName =>
        $"{Name} · {RazerIotText.Format("RazerIotLedCount", "{0} LEDs", LedCount)}";
    public int LedCount { get; }
    public ObservableCollection<string> EffectOptions { get; } = [];
    public string StatusText => RazerIotText.Get(
        _statusKey,
        _statusKey == "RazerIotStatusProbeFailed" ? "Connection failed" : "Ready");
    public string ErrorText
    {
        get => _errorText;
        internal set
        {
            if (SetField(ref _errorText, value)) OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public double BrightnessPercent
    {
        get => _brightnessPercent;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 100;
            if (SetField(ref _brightnessPercent, clamped)) OnPropertyChanged(nameof(BrightnessText));
        }
    }
    public string BrightnessText => $"{Math.Round(_brightnessPercent, MidpointRounding.AwayFromZero):0}%";
    public int SelectedEffectIndex
    {
        get => _selectedEffectIndex;
        set
        {
            if (!SetField(ref _selectedEffectIndex, Math.Clamp(value, 0, 14))) return;
            OnPropertyChanged(nameof(SelectedEffectId));
        }
    }
    public int SelectedEffectId => _selectedEffectIndex;
    public double Speed
    {
        get => _speed;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 100;
            if (SetField(ref _speed, clamped)) OnPropertyChanged(nameof(SpeedText));
        }
    }
    public string SpeedText => $"{Math.Round(_speed, MidpointRounding.AwayFromZero):0}%";
    public int Red
    {
        get => _red;
        set => SetColorField(ref _red, Math.Clamp(value, 0, 255));
    }
    public int Green
    {
        get => _green;
        set => SetColorField(ref _green, Math.Clamp(value, 0, 255));
    }
    public int Blue
    {
        get => _blue;
        set => SetColorField(ref _blue, Math.Clamp(value, 0, 255));
    }
    public string ColorHex => $"#{_red:X2}{_green:X2}{_blue:X2}";

    public string BrightnessLabel => RazerIotText.Get("RazerIotBrightness", "Brightness");
    public string EffectLabel => RazerIotText.Get("RazerIotEffect", "Effect");
    public string SpeedLabel => RazerIotText.Get("RazerIotAsRockSpeed", "Speed");
    public string ColorLabel => RazerIotText.Get("RazerIotColor", "Color");
    public string ApplyText => RazerIotText.Get("RazerIotApply", "Apply lighting");

    internal void SetStatusKey(string key)
    {
        _statusKey = key;
        OnPropertyChanged(nameof(StatusText));
    }

    internal void RefreshLocalization()
    {
        ReplaceEffectOptions(RazerIotWorkspace.AsRockEffectNames());
        OnPropertyChanged(string.Empty);
    }

    private void ReplaceEffectOptions(IReadOnlyList<string> names)
    {
        if (EffectOptions.Count == names.Count)
        {
            for (var index = 0; index < names.Count; index++)
            {
                if (!string.Equals(EffectOptions[index], names[index], StringComparison.Ordinal))
                    EffectOptions[index] = names[index];
            }
            return;
        }

        EffectOptions.Clear();
        foreach (var name in names) EffectOptions.Add(name);
    }

    internal RazerASRockChannelSettings SnapshotApplied() => _applied.Clone();

    internal RazerASRockChannelSettings SnapshotDesired() => new()
    {
        BrightnessPercent = (int)Math.Round(BrightnessPercent, MidpointRounding.AwayFromZero),
        ChromaEffectId = SelectedEffectIndex,
        Red = checked((byte)Red),
        Green = checked((byte)Green),
        Blue = checked((byte)Blue),
        Speed = (int)Math.Round(Speed, MidpointRounding.AwayFromZero),
    };

    internal void SetApplied(RazerASRockChannelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _applied = settings.Clone();
        _applied.BrightnessPercent ??= 100;
        _applied.ChromaEffectId ??= 1;
        _applied.Speed ??= 100;
        _brightnessPercent = _applied.BrightnessPercent.Value;
        _selectedEffectIndex = _applied.ChromaEffectId.Value;
        _speed = _applied.Speed.Value;
        _red = _applied.Red;
        _green = _applied.Green;
        _blue = _applied.Blue;
        OnPropertyChanged(string.Empty);
    }

    private void SetColorField(ref int field, int value, [CallerMemberName] string? propertyName = null)
    {
        if (!SetField(ref field, value, propertyName)) return;
        OnPropertyChanged(nameof(ColorHex));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}

public sealed record RazerIotStudioDeviceOption(
    string InstanceId,
    ushort ProductId,
    string Name,
    int Rows,
    int Columns,
    StudioLedLayout Layout,
    bool IsOutputAvailable,
    string Category = "iot");
