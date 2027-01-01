using System.ComponentModel;

namespace OpenSynapse.App.ViewModels;

/// <summary>One immutable cell of the 053E input -> output routing matrix.</summary>
public sealed record RazerMixer053ERouteCellViewModel(
    int Input,
    int Output,
    bool Enabled,
    string Label,
    string AccessibleName);

/// <summary>One input row in the 053E routing matrix.</summary>
public sealed record RazerMixer053ERouteRowViewModel(
    string Label,
    RazerMixer053ERouteCellViewModel Headphones,
    RazerMixer053ERouteCellViewModel Broadcast,
    RazerMixer053ERouteCellViewModel LineOut,
    RazerMixer053ERouteCellViewModel ChatMic)
{
    public IReadOnlyList<RazerMixer053ERouteCellViewModel> Cells =>
        [Headphones, Broadcast, LineOut, ChatMic];
}

/// <summary>One editable gain band in the 053E ten-band microphone EQ.</summary>
public sealed class RazerMixer053EMicEqBandViewModel : INotifyPropertyChanged
{
    private int _value;

    public RazerMixer053EMicEqBandViewModel(int index, string label)
    {
        Index = index;
        Label = label;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }
    public string Label { get; }

    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, -12, 12);
            if (_value == clamped)
            {
                return;
            }

            _value = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ValueText)));
        }
    }

    public string ValueText => _value.ToString("+0;-0;0", System.Globalization.CultureInfo.InvariantCulture) + " dB";

    internal void SetValue(int value)
    {
        _value = Math.Clamp(value, -12, 12);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ValueText)));
    }
}
