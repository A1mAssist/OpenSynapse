using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerAnalogCurvePointViewModel : INotifyPropertyChanged
{
    private double _inputPercent;
    private double _outputPercent;

    public RazerAnalogCurvePointViewModel(RazerAnalogCurvePoint point)
    {
        _inputPercent = Math.Round(point.Input * 100d / 255d, 1);
        _outputPercent = Math.Round(point.Output * 100d / 255d, 1);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double InputPercent
    {
        get => _inputPercent;
        set => Set(ref _inputPercent, Math.Round(Math.Clamp(double.IsFinite(value) ? value : _inputPercent, 0, 100), 1));
    }

    public double OutputPercent
    {
        get => _outputPercent;
        set => Set(ref _outputPercent, Math.Round(Math.Clamp(double.IsFinite(value) ? value : _outputPercent, 0, 100), 1));
    }

    public RazerAnalogCurvePoint ToPoint() => new(
        (int)Math.Clamp(Math.Round(InputPercent * 255d / 100d), 0, 255),
        (int)Math.Clamp(Math.Round(OutputPercent * 255d / 100d), 0, 255));

    private void Set(ref double field, double value, [CallerMemberName] string? name = null)
    {
        if (Math.Abs(field - value) < 0.001) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed partial class RazerHidMappingRowViewModel
{
    private string _gamepadKeymapId = RazerKeypadMappingRuntime.DefaultKeymapId;
    private byte _gamepadMode;
    private bool _gamepadSupported;
    private bool _gamepadWritable;
    private RazerKeypadGamepadBinding? _loadedGamepadBinding;
    private RazerAnalogCurveMode _gamepadCurveMode = RazerAnalogCurveMode.Official;
    private double _gamepadDeadZone;
    private bool _gamepadOutputUnavailable;
    private string? _gamepadOutputUnavailableDetail;

    public ObservableCollection<RazerAnalogCurvePointViewModel> GamepadCurvePoints { get; } = [];

    public Visibility GamepadAxisVisibility =>
        _gamepadSupported && Group == RazerHidMappingGroup.GamepadAxis
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility GamepadButtonVisibility =>
        _gamepadSupported && Group == RazerHidMappingGroup.GamepadButton
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanEditGamepad => _gamepadSupported && _gamepadWritable &&
        IsAssignmentReadable && Group == RazerHidMappingGroup.GamepadAxis;

    /// <summary>
    /// True when the virtual gamepad output cannot work on this machine, so the
    /// user sees why the axis bindings have no effect instead of a silent failure.
    /// </summary>
    public Visibility GamepadOutputUnavailableVisibility =>
        _gamepadSupported && _gamepadOutputUnavailable ? Visibility.Visible : Visibility.Collapsed;

    public string GamepadOutputUnavailableText =>
        _gamepadOutputUnavailableDetail is { Length: > 0 } detail
            ? AppStrings.FormatText("RazerMappingGamepadOutputUnavailableDetail", detail)
            : AppStrings.Text("RazerMappingGamepadOutputUnavailable");

    public IReadOnlyList<string> GamepadCurveModeOptions => AppStrings.Texts(
        "RazerMappingCurveLinear",
        "RazerMappingCurveOfficial",
        "RazerMappingCurveCustom");

    public int GamepadCurveModeIndex
    {
        get => (int)_gamepadCurveMode;
        set
        {
            if (value < 0 || value > 2 || (int)_gamepadCurveMode == value) return;
            _gamepadCurveMode = (RazerAnalogCurveMode)value;
            EnsureCurvePoints();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GamepadCustomCurveVisibility));
            OnPropertyChanged(nameof(CanAddGamepadCurvePoint));
            OnPropertyChanged(nameof(CanRemoveGamepadCurvePoint));
            OnPropertyChanged(nameof(SelectedActionText));
        }
    }

    public double GamepadDeadZone
    {
        get => _gamepadDeadZone;
        set
        {
            var normalized = double.IsFinite(value)
                ? Math.Clamp(Math.Round(value, 1), 0, RazerAnalogCurve.MaximumDeadZonePercent)
                : _gamepadDeadZone;
            if (Math.Abs(_gamepadDeadZone - normalized) < 0.001) return;
            _gamepadDeadZone = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedActionText));
        }
    }

    public double GamepadDeadZoneMaximum => RazerAnalogCurve.MaximumDeadZonePercent;

    public Visibility GamepadCustomCurveVisibility =>
        _gamepadCurveMode == RazerAnalogCurveMode.Custom ? Visibility.Visible : Visibility.Collapsed;

    public bool CanAddGamepadCurvePoint => CanEditGamepad &&
        _gamepadCurveMode == RazerAnalogCurveMode.Custom &&
        GamepadCurvePoints.Count < RazerAnalogCurve.MaximumPoints;

    public bool CanRemoveGamepadCurvePoint => CanEditGamepad &&
        _gamepadCurveMode == RazerAnalogCurveMode.Custom &&
        GamepadCurvePoints.Count > RazerAnalogCurve.MinimumPoints;

    internal void ConfigureGamepad(
        ushort productId,
        byte mode,
        string keymapId,
        RazerKeypadGamepadBinding? binding,
        bool canWrite,
        RazerVirtualGamepadStatus? outputStatus = null)
    {
        _gamepadSupported = productId == RazerKeypadInputCatalog.ProductId;
        _gamepadOutputUnavailable = outputStatus is
            { Kind: RazerVirtualGamepadStatusKind.Unavailable or RazerVirtualGamepadStatusKind.Unsupported };
        _gamepadOutputUnavailableDetail = outputStatus?.Detail;
        _gamepadMode = mode;
        _gamepadKeymapId = string.IsNullOrWhiteSpace(keymapId)
            ? RazerKeypadMappingRuntime.DefaultKeymapId
            : keymapId.Trim();
        _gamepadWritable = canWrite;
        _loadedGamepadBinding = binding?.Copy();
        _gamepadCurveMode = binding?.CurveMode ?? RazerAnalogCurveMode.Official;
        _gamepadDeadZone = binding?.DeadZonePercent ?? 0;
        GamepadCurvePoints.Clear();
        var points = binding?.Points is { Length: > 0 } saved
            ? saved
            : RazerAnalogCurve.OfficialPoints;
        foreach (var point in points)
            GamepadCurvePoints.Add(new RazerAnalogCurvePointViewModel(point));
        if (binding is null || !binding.IsAxis) EnsureCurvePoints();
        NotifyGamepadChanged();
    }

    private void EnsureCurvePoints()
    {
        if (GamepadCurvePoints.Count >= RazerAnalogCurve.MinimumPoints) return;
        GamepadCurvePoints.Clear();
        foreach (var point in RazerAnalogCurve.OfficialPoints)
            GamepadCurvePoints.Add(new RazerAnalogCurvePointViewModel(point));
    }

    internal void AddGamepadCurvePoint()
    {
        if (!CanAddGamepadCurvePoint || GamepadCurvePoints.Count < 2) return;
        var bestIndex = -1;
        var bestGap = 0;
        for (var index = 1; index < GamepadCurvePoints.Count; index++)
        {
            var left = GamepadCurvePoints[index - 1].ToPoint();
            var right = GamepadCurvePoints[index].ToPoint();
            var gap = right.Input - left.Input;
            if (gap <= bestGap) continue;
            bestGap = gap;
            bestIndex = index;
        }

        if (bestIndex < 0 || bestGap < 2) return;
        var previous = GamepadCurvePoints[bestIndex - 1].ToPoint();
        var next = GamepadCurvePoints[bestIndex].ToPoint();
        var input = previous.Input + bestGap / 2;
        var output = previous.Output + (int)Math.Round((next.Output - previous.Output) *
            (input - previous.Input) / (double)bestGap);
        GamepadCurvePoints.Insert(bestIndex, new RazerAnalogCurvePointViewModel(
            new RazerAnalogCurvePoint(input, output)));
        OnPropertyChanged(nameof(CanAddGamepadCurvePoint));
        OnPropertyChanged(nameof(CanRemoveGamepadCurvePoint));
    }

    internal void RemoveGamepadCurvePoint()
    {
        if (!CanRemoveGamepadCurvePoint) return;
        // Keep both endpoints (0% input and 100% input) and remove the last
        // adjustable interior point. The endpoints remain editable in place.
        GamepadCurvePoints.RemoveAt(GamepadCurvePoints.Count - 2);
        OnPropertyChanged(nameof(CanAddGamepadCurvePoint));
        OnPropertyChanged(nameof(CanRemoveGamepadCurvePoint));
    }

    internal RazerKeypadGamepadBinding? BuildGamepadBinding()
    {
        if (!_gamepadSupported) return null;
        if (Group == RazerHidMappingGroup.GamepadAxis)
        {
            if (!RazerKeypadGamepadActions.TryDecodeAxisOption(
                    OptionIndex, out var axis, out var direction))
            {
                return null;
            }
            EnsureCurvePoints();
            var points = _gamepadCurveMode == RazerAnalogCurveMode.Custom
                ? GamepadCurvePoints.Select(point => point.ToPoint()).ToArray()
                : RazerAnalogCurve.OfficialPoints.ToArray();
            return new RazerKeypadGamepadBinding
            {
                KeymapId = _gamepadKeymapId,
                ButtonId = ButtonId,
                Mode = _gamepadMode,
                Axis = axis,
                Direction = direction,
                CurveMode = _gamepadCurveMode,
                DeadZonePercent = _gamepadDeadZone,
                Points = points,
            };
        }

        if (Group == RazerHidMappingGroup.GamepadButton)
        {
            if (OptionIndex < 0 || OptionIndex >= RazerKeypadGamepadActions.ButtonOptions.Length)
                return null;
            return new RazerKeypadGamepadBinding
            {
                KeymapId = _gamepadKeymapId,
                ButtonId = ButtonId,
                Mode = _gamepadMode,
                Button = RazerKeypadGamepadActions.ButtonOptions[OptionIndex],
            };
        }

        return null;
    }

    internal bool ValidateGamepadBinding()
    {
        if (Group != RazerHidMappingGroup.GamepadAxis) return true;
        if (_gamepadCurveMode != RazerAnalogCurveMode.Custom) return true;
        return RazerAnalogCurve.TryValidatePoints(
            GamepadCurvePoints.Select(point => point.ToPoint()).ToArray(), out _);
    }

    private void OnGamepadGroupChanged()
    {
        if (Group == RazerHidMappingGroup.GamepadAxis) EnsureCurvePoints();
        NotifyGamepadChanged();
    }

    private void OnGamepadOptionChanged()
    {
        OnPropertyChanged(nameof(CanEditGamepad));
        OnPropertyChanged(nameof(SelectedActionText));
    }

    private void NotifyGamepadChanged()
    {
        OnPropertyChanged(nameof(GamepadAxisVisibility));
        OnPropertyChanged(nameof(GamepadButtonVisibility));
        OnPropertyChanged(nameof(CanEditGamepad));
        OnPropertyChanged(nameof(GamepadCurveModeIndex));
        OnPropertyChanged(nameof(GamepadCurveModeOptions));
        OnPropertyChanged(nameof(GamepadDeadZone));
        OnPropertyChanged(nameof(GamepadDeadZoneMaximum));
        OnPropertyChanged(nameof(GamepadCustomCurveVisibility));
        OnPropertyChanged(nameof(CanAddGamepadCurvePoint));
        OnPropertyChanged(nameof(CanRemoveGamepadCurvePoint));
        OnPropertyChanged(nameof(GamepadOutputUnavailableVisibility));
        OnPropertyChanged(nameof(GamepadOutputUnavailableText));
        OnPropertyChanged(nameof(SelectedActionText));
    }
}
