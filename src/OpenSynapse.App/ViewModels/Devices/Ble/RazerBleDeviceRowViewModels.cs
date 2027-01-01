using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerBleDeviceRowViewModel(RazerBleDevice device)
    : INotifyPropertyChanged, IDeviceBatteryRow
{
    private int? _batteryPercent;
    public string BatteryText => _batteryPercent is { } value ? $"{value}%" : string.Empty;
    public bool IsBatteryAvailable => _batteryPercent is not null;
    public event PropertyChangedEventHandler? PropertyChanged;

    public RazerBleDevice Device { get; } = device;
    internal int? EditionId { get; private set; }
    public string Name => RazerProductEditions.DisplayName(Device.ProductId, EditionId,
        string.IsNullOrWhiteSpace(Device.Name) ? "Razer BLE" : Device.Name);

    internal bool SetEdition(int? edition)
    {
        if (edition is null || edition == EditionId) return false;
        EditionId = edition;
        PropertyChanged?.Invoke(this, new(nameof(Name)));
        return true;
    }
    public string Identity => "BLE";
    public string IconGlyph => Device.ProductId == RazerLaylaProtocol.ProductId ? "\uE7F5" : "\uE962";
    public string Status => AppStrings.Text("BlackSharkStatusConnected");
    public DeviceCategory HardwareCategory => Device.ProductId == RazerLaylaProtocol.ProductId
        ? DeviceCategory.Accessory : DeviceCategory.Mouse;
    public Microsoft.UI.Xaml.Media.Brush StatusBrush { get; } =
        new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 68, 214, 44));

    /// <summary>Last value the BLE page read, reused by the tray without reconnecting.</summary>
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

public sealed class RazerBleDpiStageRowViewModel(byte index, int x, int y, int z) : INotifyPropertyChanged
{
    private double _x = x;
    private double _y = y;
    private bool _canRemove;
    private bool _isActive;

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte Index { get; } = index;
    public string Label => AppStrings.FormatText("RazerHidDpiStageLabel", Index);
    public string RemoveLabel => AppStrings.FormatText("RazerHidDpiStageRemoveLabel", Index);
    public string RemoveAutomationId => $"BleDpiStageRemove{Index}";
    public string SelectAutomationId => $"BleDpiStageSelect{Index}";
    public bool CanRemove => _canRemove;
    public bool IsActive => _isActive;
    public int Z { get; } = z;

    internal void SetState(bool active, bool canRemove)
    {
        if (_isActive != active)
        {
            _isActive = active;
            PropertyChanged?.Invoke(this, new(nameof(IsActive)));
        }
        if (_canRemove != canRemove)
        {
            _canRemove = canRemove;
            PropertyChanged?.Invoke(this, new(nameof(CanRemove)));
        }
    }

    internal void RefreshLocalization() => PropertyChanged?.Invoke(this, new(string.Empty));

    public double X
    {
        get => _x;
        set => SetField(ref _x, Math.Clamp(value, 1d, 65_535d));
    }

    public double Y
    {
        get => _y;
        set => SetField(ref _y, Math.Clamp(value, 1d, 65_535d));
    }

    private void SetField(ref double field, double value, [CallerMemberName] string? propertyName = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
