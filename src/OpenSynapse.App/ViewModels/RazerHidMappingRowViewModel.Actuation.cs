using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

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
    public double ActuationMaximum => DualStep ? 3.5 : RazerAnalogActuationCatalog.MaximumMillimeters(_actuationProductId);
    public string ActuationCurrentText => _actuation is { } value
        ? AppStrings.FormatText("MappingActuationCurrent", RazerAnalogActuationCatalog.ToMillimeters(_actuationProductId, value.Press))
        : string.Empty;
    public string ActuationLabel => AppStrings.Text("MappingActuationTitle");

    public Visibility AnalogHostVisibility { get; private set; } = Visibility.Collapsed;
    internal RazerAnalogHostOptions SavedAnalogHost { get; private set; }
    public bool RapidTrigger
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RapidSensitivityVisibility));
        }
    }
    public Visibility RapidSensitivityVisibility => RapidTrigger ? Visibility.Visible : Visibility.Collapsed;
    public double RapidDownMm { get; set; } = 0.1;
    public double RapidUpMm { get; set; } = 0.1;

    public bool CanEnableDualStep => DualStep || ActuationMillimeters < 3.6;
    public bool DualStep
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SecondStepVisibility));
            OnPropertyChanged(nameof(ActuationMaximum));
            OnPropertyChanged(nameof(CanEnableDualStep));
        }
    }
    public Visibility SecondStepVisibility => DualStep ? Visibility.Visible : Visibility.Collapsed;
    // At 1.6 mm the v1 depth is 12, below the engine's minimum make threshold of 16.
    public double SecondPointMinimum => Math.Clamp(Math.Round(ActuationMillimeters + 0.1, 1), 1.7, 3.6);
    public double SecondPointMm { get; set; } = 3.2;

    // Use the same ordered subset for the labels, saved HID usage and restored selection.
    private static readonly (string Name, byte Hid)[] SecondOutputs = RazerHidMappingActions.Keys
        .Where(key => RazerKeypadInputCatalog.IsSupportedAction(RazerHidMappingFunctions.KeyCode, [0, key.Hid]))
        .ToArray();
    private IReadOnlyList<string>? _secondKeys;
    public IReadOnlyList<string> SecondKeys => _secondKeys ??=
        SecondOutputs.Select(key => RazerMappingActionNames.Localize(key.Name)).ToArray();
    private int _secondKeyIndex = -1;
    public int SecondKeyIndex
    {
        get => _secondKeyIndex;
        set
        {
            // ComboBox clears its selection while switching rows.
            if (value == -1 || value == _secondKeyIndex) return;
            _secondKeyIndex = value;
            OnPropertyChanged();
        }
    }

    internal void LoadAnalogHost(RazerAnalogHostOptions options)
    {
        AnalogHostVisibility = Visibility.Visible;
        SavedAnalogHost = options;
        RapidTrigger = options.RapidPress != 0;
        RapidDownMm = RapidTrigger ? options.RapidPress / 10d : 0.1;
        RapidUpMm = RapidTrigger ? options.RapidRelease / 10d : 0.1;
        DualStep = options.SecondPoint != 0;
        SecondPointMm = DualStep ? options.SecondPoint / 10d : Math.Max(3.2, SecondPointMinimum);
        _secondKeyIndex = Array.FindIndex(SecondOutputs, key => key.Hid == options.SecondUsage);
        OnPropertyChanged(nameof(AnalogHostVisibility));
        OnPropertyChanged(nameof(RapidDownMm));
        OnPropertyChanged(nameof(RapidUpMm));
        OnPropertyChanged(nameof(SecondPointMm));
        OnPropertyChanged(nameof(SecondKeyIndex));
    }

    internal RazerAnalogHostOptions ReadAnalogHost(RazerAnalogHostOptions? keepSecond)
    {
        static byte Tenths(double value, double minimum, double maximum)
        {
            if (!double.IsFinite(value) || value < minimum || value > maximum)
                throw new InvalidDataException(AppStrings.Text("MappingAnalogInvalid"));
            return (byte)Math.Round(value * 10, MidpointRounding.AwayFromZero);
        }
        if (keepSecond is null && DualStep && (uint)SecondKeyIndex >= SecondOutputs.Length)
            throw new InvalidDataException(AppStrings.Text("MappingAnalogInvalid"));
        return new(RapidTrigger ? Tenths(RapidDownMm, 0.1, 2.1) : (byte)0,
            RapidTrigger ? Tenths(RapidUpMm, 0.1, 2.1) : (byte)0,
            keepSecond?.SecondPoint ?? (DualStep ? Tenths(SecondPointMm, SecondPointMinimum, 3.6) : (byte)0),
            keepSecond?.SecondUsage ?? (DualStep ? SecondOutputs[SecondKeyIndex].Hid : (byte)0));
    }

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
            OnPropertyChanged(nameof(CanEnableDualStep));
            OnPropertyChanged(nameof(SecondPointMinimum));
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
