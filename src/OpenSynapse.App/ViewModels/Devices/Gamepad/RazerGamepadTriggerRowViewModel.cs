using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerGamepadTriggerRowViewModel : INotifyPropertyChanged
{
    private int _selectedModeIndex;
    private double _startRange;
    private double _endRange;
    private int _selectedActuationIndex;
    private bool _rapidTrigger;

    internal RazerGamepadTriggerRowViewModel(byte controlId, RazerGamepadTriggerState state)
    {
        ControlId = controlId;
        HasMode = state.Mode is not null;
        HasRange = state.StartRange is not null && state.EndRange is not null;
        HasDigital = state.Digital is not null;
        _selectedModeIndex = state.Mode == RazerGamepadTriggerMode.Digital ||
            (state.Mode is null && state.StartRange is null && state.Digital is not null)
                ? 1
                : 0;
        _startRange = state.StartRange ?? 0;
        _endRange = state.EndRange ?? 100;
        _selectedActuationIndex = Math.Clamp((int)(state.Digital?.ActuationPoint ?? 0), 0, 6);
        _rapidTrigger = state.Digital?.IsRapidTrigger ?? false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public byte ControlId { get; }
    public string Title => AppStrings.Text(ControlId == 1 ? "RazerGamepadLeftTrigger" : "RazerGamepadRightTrigger");
    public bool HasMode { get; }
    public bool HasRange { get; }
    public bool HasDigital { get; }
    public bool IsAvailable => HasMode || HasRange || HasDigital;
    public Visibility Visibility => IsAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ModeVisibility => HasMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RangeVisibility =>
        HasRange && _selectedModeIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DigitalVisibility =>
        HasDigital && _selectedModeIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    public IReadOnlyList<string> ModeOptions =>
    [
        AppStrings.Text("RazerGamepadTriggerAnalog"),
        AppStrings.Text("RazerGamepadTriggerDigital"),
    ];
    public IReadOnlyList<string> ActuationOptions => ["0%", "17%", "33%", "50%", "67%", "83%", "100%"];

    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set
        {
            if (!SetField(ref _selectedModeIndex, Math.Clamp(value, 0, 1))) return;
            OnPropertyChanged(nameof(RangeVisibility));
            OnPropertyChanged(nameof(DigitalVisibility));
        }
    }

    public double StartRange
    {
        get => _startRange;
        set
        {
            if (!SetField(ref _startRange, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(RangeText));
        }
    }

    public double EndRange
    {
        get => _endRange;
        set
        {
            if (!SetField(ref _endRange, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(RangeText));
        }
    }

    public string RangeText => $"{Math.Round(StartRange)}% - {Math.Round(EndRange)}%";

    public int SelectedActuationIndex
    {
        get => _selectedActuationIndex;
        set => SetField(ref _selectedActuationIndex, Math.Clamp(value, 0, 6));
    }

    public bool RapidTrigger
    {
        get => _rapidTrigger;
        set => SetField(ref _rapidTrigger, value);
    }

    internal Func<RazerGamepadTriggerRowViewModel, CancellationToken, Task>? ApplyHandler { get; set; }

    public Task ApplyAsync(CancellationToken cancellationToken = default) =>
        ApplyHandler?.Invoke(this, cancellationToken) ?? Task.CompletedTask;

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
