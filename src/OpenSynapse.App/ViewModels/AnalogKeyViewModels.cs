using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed class AnalogKeyKeyViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private double _actuationMillimeters = 2.0;
    private bool _rapidTriggerEnabled;
    private double _rapidTriggerDownSensitivityMillimeters = 0.3;
    private double _rapidTriggerUpSensitivityMillimeters = 0.3;

    public AnalogKeyKeyViewModel(byte keyId, string label, double width)
    {
        KeyId = keyId;
        Label = label;
        Width = width;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte KeyId { get; }
    public string Label { get; }
    public double Width { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public double ActuationMillimeters
    {
        get => _actuationMillimeters;
        set => SetField(ref _actuationMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    public bool RapidTriggerEnabled
    {
        get => _rapidTriggerEnabled;
        set => SetField(ref _rapidTriggerEnabled, value);
    }

    public double RapidTriggerDownSensitivityMillimeters
    {
        get => _rapidTriggerDownSensitivityMillimeters;
        set => SetField(ref _rapidTriggerDownSensitivityMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    public double RapidTriggerUpSensitivityMillimeters
    {
        get => _rapidTriggerUpSensitivityMillimeters;
        set => SetField(ref _rapidTriggerUpSensitivityMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    public string AnalogKeyTooltipText => RapidTriggerEnabled
        ? AppStrings.FormatText(
            "AnalogKeyTooltip",
            ActuationMillimeters,
            RapidTriggerDownSensitivityMillimeters,
            RapidTriggerUpSensitivityMillimeters)
        : AppStrings.FormatText(
            "AnalogKeyTooltipRapidTriggerOff",
            ActuationMillimeters);

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(ActuationMillimeters)
            or nameof(RapidTriggerEnabled)
            or nameof(RapidTriggerDownSensitivityMillimeters)
            or nameof(RapidTriggerUpSensitivityMillimeters))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnalogKeyTooltipText)));
        }
    }
}

public sealed class AnalogKeyRowViewModel
{
    public AnalogKeyRowViewModel(int row, IReadOnlyList<AnalogKeyKeyViewModel> keys)
    {
        Row = row;
        Keys = keys;
    }

    public int Row { get; }
    public IReadOnlyList<AnalogKeyKeyViewModel> Keys { get; }
}

public sealed class AnalogSnapTapPairViewModel : INotifyPropertyChanged
{
    private AnalogKeyKeyViewModel? _key1;
    private AnalogKeyKeyViewModel? _key2;
    private byte _mode;

    public AnalogSnapTapPairViewModel(
        IReadOnlyList<AnalogKeyKeyViewModel> choices,
        AnalogKeyKeyViewModel? key1 = null,
        AnalogKeyKeyViewModel? key2 = null,
        byte mode = 0)
    {
        Choices = choices;
        _key1 = key1;
        _key2 = key2;
        _mode = mode;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<AnalogKeyKeyViewModel> Choices { get; }
    public AnalogKeyKeyViewModel? Key1
    {
        get => _key1;
        set => SetField(ref _key1, value);
    }

    public AnalogKeyKeyViewModel? Key2
    {
        get => _key2;
        set => SetField(ref _key2, value);
    }

    public byte Mode
    {
        get => _mode;
        set => SetField(ref _mode, value);
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed record AnalogDynamicKeystrokeActionOption(byte HidUsage, string Label);

public sealed record AnalogDynamicKeystrokeModifierOption(byte Mask, string Label);

public sealed record AnalogDynamicKeystrokeTriggerOption(
    DynamicKeystrokeTrigger Trigger, string Label);

public sealed record AnalogDynamicKeystrokeModeOption(
    DynamicKeystrokeInterruptMode Mode, string Label);

public sealed record AnalogDynamicKeystrokeKeyOption(byte KeyId, string Label);

public sealed class AnalogDynamicKeystrokeSlotViewModel : INotifyPropertyChanged
{
    private AnalogDynamicKeystrokeActionOption? _selectedAction;
    private AnalogDynamicKeystrokeModifierOption? _selectedModifier;
    private AnalogDynamicKeystrokeTriggerOption? _downTop;
    private AnalogDynamicKeystrokeTriggerOption? _downBottom;
    private AnalogDynamicKeystrokeTriggerOption? _upBottom;
    private AnalogDynamicKeystrokeTriggerOption? _upTop;

    public AnalogDynamicKeystrokeSlotViewModel(
        string title,
        IReadOnlyList<AnalogDynamicKeystrokeActionOption> actions,
        IReadOnlyList<AnalogDynamicKeystrokeModifierOption> modifiers,
        IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> triggers)
    {
        Title = title;
        ActionChoices = actions;
        ModifierChoices = modifiers;
        TriggerChoices = triggers;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeActionOption> ActionChoices { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeModifierOption> ModifierChoices { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> TriggerChoices { get; }

    public AnalogDynamicKeystrokeActionOption? SelectedAction
    {
        get => _selectedAction;
        set => SetField(ref _selectedAction, value);
    }

    public AnalogDynamicKeystrokeModifierOption? SelectedModifier
    {
        get => _selectedModifier;
        set => SetField(ref _selectedModifier, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? DownTop
    {
        get => _downTop;
        set => SetField(ref _downTop, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? DownBottom
    {
        get => _downBottom;
        set => SetField(ref _downBottom, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? UpBottom
    {
        get => _upBottom;
        set => SetField(ref _upBottom, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? UpTop
    {
        get => _upTop;
        set => SetField(ref _upTop, value);
    }

    public void Load(DynamicKeystrokeSlot slot)
    {
        SelectedAction = ActionChoices.FirstOrDefault(option => option.HidUsage == slot.Action.HidUsage)
            ?? ActionChoices[0];
        SelectedModifier = ModifierChoices.FirstOrDefault(option => option.Mask == slot.Action.Modifiers)
            ?? ModifierChoices[0];
        DownTop = FindTrigger(slot.DownTop);
        DownBottom = FindTrigger(slot.DownBottom);
        UpBottom = FindTrigger(slot.UpBottom);
        UpTop = FindTrigger(slot.UpTop);
    }

    public DynamicKeystrokeSlot ToModel() => new()
    {
        Action = new DynamicKeystrokeAction
        {
            HidUsage = SelectedAction?.HidUsage ?? 0,
            Modifiers = SelectedModifier?.Mask ?? 0,
        },
        DownTop = DownTop?.Trigger ?? DynamicKeystrokeTrigger.None,
        DownBottom = DownBottom?.Trigger ?? DynamicKeystrokeTrigger.None,
        UpBottom = UpBottom?.Trigger ?? DynamicKeystrokeTrigger.None,
        UpTop = UpTop?.Trigger ?? DynamicKeystrokeTrigger.None,
    };

    private AnalogDynamicKeystrokeTriggerOption FindTrigger(DynamicKeystrokeTrigger trigger) =>
        TriggerChoices.First(option => option.Trigger == trigger);

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
