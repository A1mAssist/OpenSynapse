using System.ComponentModel;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerGamepadButtonAssignmentRowViewModel : INotifyPropertyChanged
{
    private RazerGamepadButtonAssignment _assignment;
    private int _selectedAssignmentIndex;

    public RazerGamepadButtonAssignmentRowViewModel(RazerGamepadButtonAssignment assignment, string? buttonName = null)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        _assignment = assignment;
        ButtonName = buttonName ?? Enum.GetName((RazerGamepadControllerButton)assignment.ButtonId) ??
            Enum.GetName((RazerGamepadButtonId)assignment.ButtonId) ??
            $"Button 0x{assignment.ButtonId:X2}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal RazerGamepadButtonAssignment Assignment => _assignment;
    public string ButtonName { get; private set; }
    public byte ButtonId => _assignment.ButtonId;
    public string MappingInputId => ButtonId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string InputIdentityText => $"0x{ButtonId:X2}";

    public string AssignmentDisplayText
    {
        get
        {
            var preset = RazerGamepadAssignmentPresets.All.FirstOrDefault(preset =>
                preset.Definition is { } definition && definition.Function == _assignment.Function &&
                definition.Size == _assignment.DataSize &&
                definition.Data.Take(definition.Size).SequenceEqual(_assignment.Data.Take(_assignment.DataSize)));
            return preset is null ? AssignmentText : AppStrings.Text(preset.LabelKey);
        }
    }

    public string AssignmentText
    {
        get
        {
            var function = Enum.GetName(_assignment.Function) ?? $"0x{(byte)_assignment.Function:X2}";
            var dataSize = Math.Min(_assignment.DataSize, _assignment.Data.Count);
            return $"{function} [{string.Join(" ", _assignment.Data.Take(dataSize).Select(value => $"{value:X2}"))}]";
        }
    }

    public string ModeText => AppStrings.Text(_assignment.Mode == RazerGamepadButtonMode.Hypershift
        ? "RazerGamepadModeHypershift"
        : "RazerGamepadModeNormal");
    public IReadOnlyList<string> AssignmentOptions =>
        RazerGamepadAssignmentPresets.All.Select(preset => AppStrings.Text(preset.LabelKey)).ToArray();

    public int SelectedAssignmentIndex
    {
        get => _selectedAssignmentIndex;
        set
        {
            var index = Math.Clamp(value, 0, RazerGamepadAssignmentPresets.All.Count - 1);
            if (_selectedAssignmentIndex == index) return;
            _selectedAssignmentIndex = index;
            PropertyChanged?.Invoke(this, new(nameof(SelectedAssignmentIndex)));
            PropertyChanged?.Invoke(this, new(nameof(CanApply)));
        }
    }

    public bool CanApply => SelectedAssignmentIndex > 0;

    internal RazerGamepadAssignmentPreset SelectedPreset =>
        RazerGamepadAssignmentPresets.All[SelectedAssignmentIndex];

    internal void UpdateAssignment(RazerGamepadButtonAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        _assignment = assignment;
        PropertyChanged?.Invoke(this, new(nameof(Assignment)));
        PropertyChanged?.Invoke(this, new(nameof(AssignmentText)));
        PropertyChanged?.Invoke(this, new(nameof(AssignmentDisplayText)));
        PropertyChanged?.Invoke(this, new(nameof(ModeText)));
    }

    public void RefreshLocalization(string? buttonName = null)
    {
        if (buttonName is not null) ButtonName = buttonName;
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
}
