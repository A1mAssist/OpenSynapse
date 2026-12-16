using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// One of the three system-information slides (left/right item). The hardware wire
/// format stores six type nibbles plus twelve coordinate bytes; keeping each slot as
/// a bound row prevents the UI from silently filling missing bytes with zeroes.
/// </summary>
public sealed class OledSystemInfoSlotViewModel : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<string> SharedTypeOptions =
    [
        AppStrings.Text("OledSystemInfoItemNone"),
        AppStrings.Text("OledSystemInfoItemCpuUsage"),
        AppStrings.Text("OledSystemInfoItemCpuTemperature"),
        AppStrings.Text("OledSystemInfoItemGpuUsage"),
        AppStrings.Text("OledSystemInfoItemGpuTemperature"),
        AppStrings.Text("OledSystemInfoItemMemoryUsage"),
        AppStrings.Text("OledSystemInfoItemDate"),
        AppStrings.Text("OledSystemInfoItemTime"),
        AppStrings.Text("OledSystemInfoItemLaptopBattery"),
        AppStrings.Text("OledSystemInfoItemKeyboardBattery"),
    ];

    private int _typeIndex;
    private double _x;
    private double _y;

    public OledSystemInfoSlotViewModel(int index) =>
        Label = AppStrings.FormatText("OledSystemInfoSlotLabel", index);

    public string Label { get; }
    // A normal instance property is required for WinUI {Binding}; a static property
    // with the same name is not resolved by the runtime binding engine.
    public IReadOnlyList<string> TypeOptions => SharedTypeOptions;

    public int TypeIndex
    {
        get => _typeIndex;
        set => SetField(ref _typeIndex, Math.Clamp(value, 0, SharedTypeOptions.Count - 1));
    }

    public double X
    {
        get => _x;
        set => SetField(ref _x, Math.Clamp(value, 0, 255));
    }

    public double Y
    {
        get => _y;
        set => SetField(ref _y, Math.Clamp(value, 0, 255));
    }

    internal void Load(int typeIndex, int x, int y)
    {
        TypeIndex = typeIndex;
        X = x;
        Y = y;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>Documented class 0x17 display choices shared by the keyboard and Kraken pages.</summary>
public static class OledDisplayOptions
{
    public static IReadOnlyList<string> HomeTypes { get; } =
    [
        AppStrings.Text("OledHomeTypeAnimation"),
        AppStrings.Text("OledHomeTypeImage"),
        AppStrings.Text("OledHomeTypeBanner"),
        AppStrings.Text("OledHomeTypeDeviceInfo"),
        AppStrings.Text("OledHomeTypeEmote"),
        AppStrings.Text("OledHomeTypeAudioDisplay"),
        AppStrings.Text("OledHomeTypeSystemInfo"),
        AppStrings.Text("OledHomeTypeOff"),
    ];

    public static IReadOnlyList<string> Toggle { get; } =
        [AppStrings.Text("OledOptionOff"), AppStrings.Text("OledOptionOn")];

    public static IReadOnlyList<string> TopBottom { get; } =
        [AppStrings.Text("OledPositionTop"), AppStrings.Text("OledPositionBottom")];

    public static IReadOnlyList<string> ScrollDirections { get; } =
    [
        AppStrings.Text("OledScrollRightToLeft"),
        AppStrings.Text("OledScrollLeftToRight"),
        AppStrings.Text("OledScrollBottomToTop"),
        AppStrings.Text("OledScrollTopToBottom"),
    ];

    public static IReadOnlyList<string> BannerImages { get; } =
        Enumerable.Range(1, 8).Select(index => AppStrings.FormatText("OledBannerImageFormat", index)).ToArray();

    public static IReadOnlyList<string> AnimationSlots { get; } =
        Enumerable.Range(1, 6).Select(index => AppStrings.FormatText("OledSlotFormat", index)).ToArray();

    public static IReadOnlyList<string> ImageSlots { get; } =
        Enumerable.Range(1, 10).Select(index => AppStrings.FormatText("OledSlotFormat", index)).ToArray();

    public static IReadOnlyList<string> VisualizerTypes { get; } = ["0", "1", "2"];

    public static IReadOnlyList<string> TimeFormats { get; } =
        [AppStrings.Text("OledTimeFormat12Hour"), AppStrings.Text("OledTimeFormat24Hour")];

    public static IReadOnlyList<string> TemperatureFormats { get; } =
        [AppStrings.Text("OledTemperatureCelsius"), AppStrings.Text("OledTemperatureFahrenheit")];

    public static int? ToTimeFormatOption(int? wireFormat) =>
        wireFormat switch { 2 => 1, 0 or 1 => 0, _ => null };

    public static int ToTimeFormatWire(int option) => option == 1 ? 2 : 0;
}
