namespace OpenSynapse.App.ViewModels;

public enum DeviceSelectorItemKind
{
    Blade,
    RazerHid,
    Kraken,
    BlackShark,
    HeadsetAudio,
    Keyboard,
    Gamepad,
    CoolingPad,
    Chroma,
    Ble,
    AwBleHeadset,
    ApBleHeadset,
    Kiyo,
    Iot,
    PackMouse,
}

public sealed class DeviceSelectorItemViewModel
{
    public DeviceSelectorItemViewModel(
        DeviceSelectorItemKind kind,
        string name,
        string iconGlyph,
        object? source = null)
    {
        Kind = kind;
        Name = name;
        IconGlyph = iconGlyph;
        Source = source;
    }

    public DeviceSelectorItemKind Kind { get; }
    public string Name { get; }
    public string IconGlyph { get; }
    public object? Source { get; }
}

