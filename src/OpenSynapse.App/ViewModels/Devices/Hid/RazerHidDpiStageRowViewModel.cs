using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerHidDpiStageRowViewModel : MouseDpiStageRowViewModel
{
    public RazerHidDpiStageRowViewModel(byte number, int x, int y, bool isEditable)
        : this(number, x, y, 0, isEditable, 100)
    {
    }

    public RazerHidDpiStageRowViewModel(byte number, int x, int y, int z, bool isEditable)
        : this(number, x, y, z, isEditable, 100)
    {
    }

    public RazerHidDpiStageRowViewModel(
        byte number,
        int x,
        int y,
        int z,
        bool isEditable,
        int step, int maximum = 45_000, bool independent = true)
        : base(number, x, y, z, isEditable, 100, maximum, step, independent)
    {
    }
}

internal interface IMouseDpiStageEditor
{
    bool FixedStageCount => false;
    bool AddDpiStage();
    bool RemoveDpiStage(MouseDpiStageRowViewModel row);
    bool SelectDpiStage(MouseDpiStageRowViewModel row);
}

public class MouseDpiStageRowViewModel : INotifyPropertyChanged
{
    private int _x;
    private int _y;
    private bool _isEditable;
    private bool _isActive;
    private bool _canRemove;

    internal MouseDpiStageRowViewModel(byte number, int x, int y, int z, bool isEditable,
        int minimum, int maximum, int step, bool independent, bool displayOnly = false)
    {
        Number = number;
        _x = x;
        _y = y;
        Z = z;
        _isEditable = isEditable;
        Minimum = minimum;
        Step = step;
        Maximum = maximum;
        Independent = independent;
        EditorVisibility = displayOnly ? Visibility.Collapsed : Visibility.Visible;
        ValueVisibility = displayOnly ? Visibility.Visible : Visibility.Collapsed;
        StageBrush = new SolidColorBrush(StageColor(number));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public byte Number { get; }
    public int Z { get; }
    public int Step { get; }
    public int Minimum { get; }
    public int Maximum { get; }
    private bool Independent { get; }
    public bool IsYEditable => Independent && IsEditable;
    public bool IsSelectable { get; private set; }
    public bool IsEditable => _isEditable;
    public Visibility EditorVisibility { get; }
    public Visibility ValueVisibility { get; }
    public bool IsActive => _isActive;
    public bool CanRemove => _canRemove;
    public string Label => AppStrings.FormatText("RazerHidDpiStageLabel", Number);
    public string XLabel => $"{Label} · X";
    public string YLabel => $"{Label} · Y";
    public string RemoveLabel => AppStrings.FormatText("RazerHidDpiStageRemoveLabel", Number);
    public string RemoveAutomationId => $"HidDpiStageRemove{Number}";
    public string SelectAutomationId => $"HidDpiStageSelect{Number}";
    // Synapse marks stages 1..5 red, green, blue, cyan and yellow.
    public SolidColorBrush StageBrush { get; }
    internal void SetIndicator((byte R, byte G, byte B)? rgb) => StageBrush.Color = rgb is { } c
        ? Color.FromArgb(255, c.R, c.G, c.B) : StageColor(Number);

    public int X
    {
        get => _x;
        set
        {
            if (_x == value) return;
            SetField(ref _x, value);
            if (!Independent) Y = value;
        }
    }
    public int Y { get => _y; set => SetField(ref _y, value); }

    public void RefreshLocalization() => PropertyChanged?.Invoke(this, new(string.Empty));

    public void SetEditable(bool value)
    {
        if (_isEditable == value) return;
        _isEditable = value;
        PropertyChanged?.Invoke(this, new(nameof(IsEditable)));
        PropertyChanged?.Invoke(this, new(nameof(IsYEditable)));
    }

    public void SetSelectable(bool value)
    {
        if (IsSelectable == value) return;
        IsSelectable = value;
        PropertyChanged?.Invoke(this, new(nameof(IsSelectable)));
    }

    public void SetActive(bool value)
    {
        if (_isActive == value) return;
        _isActive = value;
        PropertyChanged?.Invoke(this, new(nameof(IsActive)));
    }

    public void SetRemovable(bool value)
    {
        if (_canRemove == value) return;
        _canRemove = value;
        PropertyChanged?.Invoke(this, new(nameof(CanRemove)));
    }

    private void SetField(ref int field, int value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }

    private static Color StageColor(byte number) => number switch
    {
        1 => Color.FromArgb(255, 0xFF, 0x00, 0x00),
        2 => Color.FromArgb(255, 0x00, 0xFF, 0x00),
        3 => Color.FromArgb(255, 0x00, 0x7E, 0xF5),
        4 => Color.FromArgb(255, 0x00, 0xFF, 0xFF),
        5 => Color.FromArgb(255, 0xFF, 0xFF, 0x00),
        6 => Color.FromArgb(255, 0xCE, 0x80, 0xFF),
        _ => Color.FromArgb(255, 0x80, 0x80, 0x80),
    };
}
