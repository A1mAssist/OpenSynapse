using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenSynapse.App.ViewModels;

/// <summary>One editable temperature/RPM breakpoint in the pad's custom fan curve.</summary>
public sealed class CoolingPadCurvePointViewModel : INotifyPropertyChanged
{
    private int _celsius;
    private int _rpm;

    public CoolingPadCurvePointViewModel(int celsius = 0, int rpm = 0)
    {
        _celsius = celsius;
        _rpm = rpm;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Zero leaves the row unused.</summary>
    public int Celsius
    {
        get => _celsius;
        set => SetField(ref _celsius, Math.Clamp(value, 0, 120));
    }

    public int Rpm
    {
        get => _rpm;
        set => SetField(ref _rpm, Math.Clamp(value, 500, 2700));
    }

    public bool IsUsed => Celsius > 0;

    private bool SetField(ref int field, int value, [CallerMemberName] string? name = null)
    {
        if (field == value)
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new(name));
        if (name == nameof(Celsius))
        {
            PropertyChanged?.Invoke(this, new(nameof(IsUsed)));
        }

        return true;
    }
}
