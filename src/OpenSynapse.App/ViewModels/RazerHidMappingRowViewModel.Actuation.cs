using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingRowViewModel
{
    private ushort _actuationProductId;
    private RazerAnalogActuation? _actuation;
    private double _actuationMillimeters;
    private bool _actuationBusy;
    private bool _actuationWritable;

    internal RazerAnalogActuation? Actuation => _actuation;
    public Visibility ActuationVisibility => _actuation.HasValue ? Visibility.Visible : Visibility.Collapsed;
    public bool CanEditActuation => _actuation.HasValue && _actuationWritable && !_actuationBusy && IsAssignmentReadable;
    public double ActuationMinimum => RazerAnalogActuationCatalog.MinimumMillimeters(_actuationProductId);
    public double ActuationMaximum => RazerAnalogActuationCatalog.MaximumMillimeters(_actuationProductId);
    public string ActuationCurrentText => _actuation is { } value
        ? AppStrings.FormatText("MappingActuationCurrent", RazerAnalogActuationCatalog.ToMillimeters(_actuationProductId, value.Press))
        : string.Empty;
    public string ActuationLabel => AppStrings.Text("MappingActuationTitle");

    public double ActuationMillimeters
    {
        get => _actuationMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            var snapped = Math.Round(Math.Clamp(value, ActuationMinimum, ActuationMaximum), 1,
                MidpointRounding.AwayFromZero);
            if (_actuationMillimeters == snapped) return;
            _actuationMillimeters = snapped;
            OnPropertyChanged();
        }
    }

    internal void ConfigureActuation(ushort productId, RazerAnalogActuation? value, bool canWrite = true)
    {
        _actuationProductId = productId;
        _actuationWritable = canWrite;
        _actuation = RazerAnalogActuationCatalog.IsSupported(productId) ? value : null;
        if (_actuation is { } actual)
            ActuationMillimeters = RazerAnalogActuationCatalog.ToMillimeters(productId, actual.Press);
        OnPropertyChanged(nameof(ActuationVisibility));
        OnPropertyChanged(nameof(ActuationMinimum));
        OnPropertyChanged(nameof(ActuationMaximum));
        OnPropertyChanged(nameof(ActuationCurrentText));
        OnPropertyChanged(nameof(CanEditActuation));
    }

    internal void SetActuationBusy(bool busy)
    {
        _actuationBusy = busy;
        OnPropertyChanged(nameof(CanEditActuation));
    }
}
