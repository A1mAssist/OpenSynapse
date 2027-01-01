using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace OpenSynapse.App.ViewModels;

public sealed class ConnectedDeviceRowViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly Brush ConnectedBrush =
        new SolidColorBrush(Color.FromArgb(255, 68, 214, 44));
    private static readonly Brush NeutralBrush =
        new SolidColorBrush(Color.FromArgb(255, 255, 181, 71));
    public ConnectedDeviceRowViewModel(DeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = source.Access;
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = source.IsAvailable ||
            (source.IsPresent && source.ProtocolFamily == DeviceProtocolFamilies.Viper);
        // Presence is enough to list the device. A failed telemetry probe changes its
        // status; it must not make the laptop or a sleeping wireless mouse disappear.
        IsVisible = source.IsPresent || DeviceProtocolFamilies.IsBlade(source.ProtocolFamily);
    }

    public ConnectedDeviceRowViewModel(RazerHidDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        IsReady = source.Connection.IsReady;
        Access = IsReady ? AppStrings.Text("Text_5965520A")
            : RazerHidConnectionText.Error(source.Connection);
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        // Keep the visibility contract with the connection so Chroma fallback rows
        // use the exact same answer when deciding whether this native card covers them.
        IsVisible = source.Connection.ShowsDeviceCard;
    }

    internal ConnectedDeviceRowViewModel(PackMouseViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = MainViewModel.DeviceSourceIdentity(source, Name);
        ProductImage = source.ProductImage;
        if (source.Editor.Capabilities.BatteryUnit == PackBatteryUnit.Level) BatteryGaugeVisibility = Visibility.Collapsed;
        IsReady = source.Editor.Device.Access == DeviceAccessState.Available;
        Access = AppStrings.Text(IsReady ? "ProfileDeviceConnected" : "PackBusy");
        IconGlyph = "\uE962";
        Category = DeviceCategory.Mouse;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerHidKrakenDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = source.Connection.IsReady
            ? AppStrings.Text("Text_5965520A")
            : AppStrings.Text("Text_40985721");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = source.Connection.IsReady;
        IsVisible = source.Connection.IsReady;
    }

    public ConnectedDeviceRowViewModel(RazerChromaDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerBleDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }
    public ConnectedDeviceRowViewModel(RazerAwBleHeadsetRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerApBleHeadsetRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerKeyboardDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerGamepadDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(RazerCoolingPadViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = DeviceCategory.Accessory;
        IsReady = source.IsConnected;
        IsVisible = source.IsConnected;
    }

    public ConnectedDeviceRowViewModel(RazerKiyoViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = source.IsConnected;
        IsVisible = source.IsConnected;
    }

    public ConnectedDeviceRowViewModel(RazerHeadsetAudioDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = string.IsNullOrEmpty(source.Error);
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(BlackSharkDeviceRowViewModel source)
    {
        Source = source;
        Name = source.Name;
        Identity = source.Identity;
        Access = AppStrings.Text("Text_5965520A");
        IconGlyph = source.IconGlyph;
        Category = source.HardwareCategory;
        IsReady = true;
        IsVisible = true;
    }

    public ConnectedDeviceRowViewModel(PhilipsHueViewModel source)
    {
        Source = source;
        Name = AppStrings.Text("HueTitle");
        Identity = source.DeviceIdentity;
        Access = source.DeviceStatusText;
        IconGlyph = "\uE706";
        Category = DeviceCategory.Accessory;
        IsReady = source.IsReady;
        // An unpaired bridge is an onboarding candidate, not a device in the list.
        IsVisible = source.IsConfigured;
    }

    public ConnectedDeviceRowViewModel(RazerIotWorkspace source)
    {
        Source = source;
        Name = source.TitleText;
        Identity = $"iot:{source.IotDevices.FirstOrDefault()?.Host ?? "asrock"}";
        Access = source.HasAsRock && !source.HasIotDevices
            ? source.AsRockStatusText : source.IotStatusText;
        IconGlyph = "\uE945";
        Category = DeviceCategory.Accessory;
        IsReady = source.HasAsRock || (source.HasIotDevices && source.IotAvailability.IsReady);
        IsVisible = source.HasDevices;
    }

    public object Source { get; }
    /// <summary>
    /// The live row behind this snapshot. Cards bind through it so a poll result repaints
    /// the battery without rebuilding the list.
    /// </summary>
    public IDeviceBatteryRow BatteryRow => Source as IDeviceBatteryRow ?? NoBatteryRow.Instance;
    public Visibility BatteryGaugeVisibility { get; } = Visibility.Visible;
    public string Name { get; }
    public string Identity { get; }
    public string Access { get; }
    public string IconGlyph { get; }
    /// <summary>Chroma product art reuses the Studio image cache, so no extra download.</summary>
    public ushort ProductId => ParseProductId(Identity);
    internal (ushort ProductId, int EditionId) ImageKey
    {
        get
        {
            if (Source is PackMouseViewModel) return default;
            var pid = Source is RazerBleDeviceRowViewModel ble ? ble.Device.ProductId : ProductId;
            int? edition = Source switch
            {
                RazerHidDeviceRowViewModel hid => hid.Connection.EditionId,
                RazerHeadsetAudioDeviceRowViewModel headset => headset.EditionId,
                RazerBleDeviceRowViewModel mouse => mouse.EditionId,
                _ => null,
            };
            return (RazerProductEditions.ProductId(pid), RazerProductEditions.ArtworkEdition(pid, edition));
        }
    }
    public ImageSource? ProductImage { get; private set; }
    public Visibility IconVisibility => ProductImage is null ? Visibility.Visible : Visibility.Collapsed;

    internal void SetProductImage(ImageSource image)
    {
        ProductImage = image;
        PropertyChanged?.Invoke(this, new(nameof(ProductImage)));
        PropertyChanged?.Invoke(this, new(nameof(IconVisibility)));
    }

    private static ushort ParseProductId(string identity)
    {
        var marker = identity.LastIndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        return marker >= 0 && marker + 8 <= identity.Length &&
            ushort.TryParse(
                identity.AsSpan(marker + 4, 4),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var productId)
            ? productId
            : (ushort)0;
    }

    public DeviceCategory Category { get; }
    public bool IsReady { get; }
    public bool IsVisible { get; }
    public string Error => Source switch
    {
        RazerHidDeviceRowViewModel row => row.Error,
        RazerHidKrakenDeviceRowViewModel row => row.Error,
        RazerKeyboardDeviceRowViewModel row => row.Error,
        RazerGamepadDeviceRowViewModel row => row.Error,
        RazerChromaDeviceRowViewModel row => row.Error,
        RazerHeadsetAudioDeviceRowViewModel row => row.Error,
        RazerKiyoViewModel row => row.ErrorText,
        BlackSharkDeviceRowViewModel row => row.Error,
        RazerCoolingPadViewModel row => row.ErrorText,
        PhilipsHueViewModel row => row.ErrorText,
        _ => string.Empty,
    };
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public Brush StatusBrush
    {
        get
        {
            if (new AccessibilitySettings().HighContrast)
                return new SolidColorBrush(new UISettings().GetColorValue(UIColorType.Foreground));
            return Source switch
            {
                DeviceRowViewModel row => row.StatusBrush,
                RazerHidDeviceRowViewModel row => row.StatusBrush,
                PackMouseViewModel when IsReady => ConnectedBrush,
                RazerHidKrakenDeviceRowViewModel row => row.StatusBrush,
                RazerBleDeviceRowViewModel row => row.StatusBrush,
                RazerApBleHeadsetRowViewModel => ConnectedBrush,
                RazerAwBleHeadsetRowViewModel => ConnectedBrush,
                BlackSharkDeviceRowViewModel row => row.StatusBrush,
                RazerKeyboardDeviceRowViewModel row => row.StatusBrush,
                RazerGamepadDeviceRowViewModel row => row.StatusBrush,
                RazerHeadsetAudioDeviceRowViewModel row => row.StatusBrush,
                RazerKiyoViewModel => ConnectedBrush,
                RazerChromaDeviceRowViewModel row => row.StatusBrush,
                RazerCoolingPadViewModel row => row.StatusBrush,
                PhilipsHueViewModel row => row.StatusBrush,
                _ => NeutralBrush,
            };
        }
    }
    public int SortOrder => Category switch
    {
        DeviceCategory.Laptop => 0,
        DeviceCategory.Keyboard => 1,
        DeviceCategory.Mouse => 2,
        _ => 3,
    };

    private sealed class NoBatteryRow : IDeviceBatteryRow
    {
        public static NoBatteryRow Instance { get; } = new();
        public bool IsBatteryAvailable => false;
        public string BatteryText => string.Empty;
        public int? BatteryPercent => null;
    }
}
