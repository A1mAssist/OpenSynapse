using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerGamepadStickRowViewModel : INotifyPropertyChanged
{
    private double _sensitivity;
    private double _deadZone;
    private readonly ushort _softBumper;
    private readonly ushort _deltaThreshold;
    private bool _preventDoubleDeadZone;
    private int _selectedCircularityIndex;

    internal RazerGamepadStickRowViewModel(byte controlId, RazerGamepadStickState state)
    {
        ControlId = controlId;
        HasSensitivity = state.Sensitivity is not null;
        HasZones = state.Zones is not null;
        HasCircularity = state.Circularity is not null;
        _sensitivity = state.Sensitivity ?? 50;
        _deadZone = state.Zones?.DeadZone ?? 7;
        _softBumper = state.Zones?.SoftBumper ?? 0;
        _deltaThreshold = state.Zones?.DeltaThreshold ?? 0;
        _preventDoubleDeadZone = state.Zones?.PreventDoubleDeadZone ?? false;
        _selectedCircularityIndex = state.Circularity == RazerGamepadCircularity.Circular ? 1 : 0;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal byte ControlId { get; }
    public string Title => AppStrings.Text(ControlId == 1 ? "RazerGamepadLeftStick" : "RazerGamepadRightStick");
    public bool HasSensitivity { get; }
    public bool HasZones { get; }
    public bool HasCircularity { get; }
    internal ushort ZoneSoftBumper => _softBumper;
    internal ushort ZoneDeltaThreshold => _deltaThreshold;
    public bool IsAvailable => HasSensitivity || HasZones || HasCircularity;
    public Visibility Visibility => IsAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SensitivityVisibility => HasSensitivity ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ZonesVisibility => HasZones ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CircularityVisibility => HasCircularity ? Visibility.Visible : Visibility.Collapsed;
    public IReadOnlyList<string> CircularityOptions =>
    [
        AppStrings.Text("RazerGamepadCircularityStandard"),
        AppStrings.Text("RazerGamepadCircularityCircular"),
    ];

    public double Sensitivity
    {
        get => _sensitivity;
        set
        {
            if (!SetField(ref _sensitivity, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(SensitivityText));
        }
    }

    public string SensitivityText => $"{Math.Round(Sensitivity)}%";

    public double DeadZone
    {
        get => _deadZone;
        set
        {
            if (!SetField(ref _deadZone, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(DeadZoneText));
        }
    }

    public string DeadZoneText => $"{Math.Round(DeadZone)}%";

    public bool PreventDoubleDeadZone
    {
        get => _preventDoubleDeadZone;
        set => SetField(ref _preventDoubleDeadZone, value);
    }

    public int SelectedCircularityIndex
    {
        get => _selectedCircularityIndex;
        set => SetField(ref _selectedCircularityIndex, Math.Clamp(value, 0, 1));
    }

    internal Func<RazerGamepadStickRowViewModel, CancellationToken, Task>? ApplyHandler { get; set; }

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
