using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerThermalChannelRowViewModel : INotifyPropertyChanged
{
    private readonly Func<RazerThermalChannelRowViewModel, CancellationToken, Task> _apply;
    private double _target;
    private int? _currentRpm;
    private int? _actualDuty;
    private int? _mode;
    private bool _connected;
    private bool _isBusy;
    private string _statusText = string.Empty;

    internal RazerThermalChannelRowViewModel(
        RazerThermalChannel channel,
        bool isPwm,
        Func<RazerThermalChannelRowViewModel, CancellationToken, Task> apply)
    {
        _apply = apply;
        Index = channel.Index;
        var label = AppStrings.Text(channel.Kind == RazerThermalChannelKind.Pump
            ? "AccessoryThermalCurvePump" : "AccessoryThermalCurveFan");
        Name = isPwm ? $"{label} {channel.Index}" : label;
        Kind = channel.Kind;
        IsPwm = isPwm;
        Maximum = isPwm ? RazerThermalAccessoryProtocol.PwmMaximumRpm : 100;
        Step = isPwm ? RazerThermalAccessoryProtocol.PwmRpmPerUnit : 1;
        Unit = isPwm ? "RPM" : "%";
        Update(channel);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int Index { get; }
    public string Name { get; }
    internal RazerThermalChannelKind Kind { get; }
    public bool IsPwm { get; }
    public double Minimum => 0;
    public double Maximum { get; }
    public double Step { get; }
    public string Unit { get; }
    public string CurrentRpmText => _currentRpm is { } rpm ? $"{rpm} RPM" : "--";
    public string ActualDutyText => _actualDuty is { } duty ? $"{duty}%" : string.Empty;
    public string ModeText => _mode switch
    {
        0 => AppStrings.Text("CoolingPadCurveManual"),
        1 => AppStrings.Text("CoolingPadModeQuiet"),
        2 => AppStrings.Text("CoolingPadModeBalanced"),
        3 => AppStrings.Text("CoolingPadModePerformance"),
        _ => string.Empty,
    };

    public double Target
    {
        get => _target;
        set
        {
            if (!SetField(ref _target, double.IsFinite(value) ? Math.Clamp(value, Minimum, Maximum) : double.NaN)) return;
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public bool CanEdit => _connected && !_isBusy;
    public bool CanApply => CanEdit && double.IsFinite(Target) && Target % Step == 0;
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }

    internal void Update(RazerThermalChannel channel)
    {
        _connected = channel.Connected && channel.ReadError is null;
        _currentRpm = _connected ? channel.CurrentRpm : null;
        _actualDuty = _connected ? channel.ActualDuty : null;
        _mode = _connected ? channel.Mode : null;
        var target = IsPwm ? channel.TargetRpm : channel.TargetDuty;
        _target = _connected && target.HasValue ? target.Value : double.NaN;
        _statusText = channel.ReadError is not null ? AppStrings.Text("DiagnosticProtocolFailedStatus")
            : !_connected ? AppStrings.Text("CoolingPadStatusNotConnected") : string.Empty;
        OnPropertyChanged(string.Empty);
    }

    [NotProfileScoped]
    internal async Task ApplyAsync(CancellationToken cancellationToken)
    {
        if (!CanApply) return;
        IsBusy = true;
        try
        {
            StatusText = string.Empty;
            await _apply(this, cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal void ApplyStatus(string text) => StatusText = text;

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

public sealed class RazerThermalCurvePointViewModel
{
    internal RazerThermalCurvePointViewModel(int index, byte temperature)
    {
        Index = index;
        Temperature = temperature;
    }

    public int Index { get; }
    public int Temperature { get; set; }
}

/// <summary>
/// Standalone thermal accessory page for the Hanbo AIO (fan + pump) and the PWM PC fan
/// controller (one row per detected channel). Writes are verified by a readback.
/// </summary>
public sealed class RazerThermalAccessoryViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly IPerformanceMonitor? _performanceMonitor;
    private RazerThermalAccessoryService? _service;
    private bool _isConnected;
    private bool _isBusy;
    private string _name = string.Empty;
    private string _statusText = string.Empty;
    private string _errorText = string.Empty;
    private string _cpuTemperatureText = "--";
    private string _gpuTemperatureText = "--";
    private string _curveStatusText = string.Empty;
    private int _selectedModeIndex;
    private int _selectedCurveKindIndex;
    private double _pumpBrightness = 100;
    private double _fanBrightness = 100;

    internal RazerThermalAccessoryViewModel(
        ushort productId,
        Action<string>? diagnostic = null,
        IPerformanceMonitor? performanceMonitor = null)
    {
        _productId = productId;
        _diagnostic = diagnostic;
        _performanceMonitor = performanceMonitor;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RazerThermalChannelRowViewModel> Channels { get; } = new();
    public ObservableCollection<RazerThermalCurvePointViewModel> CurvePoints { get; } = new();
    public string Name { get => _name; private set => SetField(ref _name, value); }
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!SetField(ref _errorText, value)) return;
            PropertyChanged?.Invoke(this, new(nameof(HasError)));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!SetField(ref _isConnected, value)) return;
            OnPropertyChanged(nameof(CanEditCurve));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEditCurve));
        }
    }
    public string CpuTemperatureText { get => _cpuTemperatureText; private set => SetField(ref _cpuTemperatureText, value); }
    public string GpuTemperatureText { get => _gpuTemperatureText; private set => SetField(ref _gpuTemperatureText, value); }
    public bool IsHanbo => _productId == RazerThermalAccessoryProtocol.HanboProductId;
    public bool IsPwm => _productId == RazerThermalAccessoryProtocol.PwmProductId;
    public bool ShowTemperatures => IsHanbo && _performanceMonitor is not null;
    public bool ShowModes => IsHanbo;
    public bool ShowCurve => IsHanbo;
    public bool ShowLighting => IsHanbo;
    public bool CanEditCurve => IsHanbo && IsConnected && !IsBusy;
    public string CurveStatusText
    {
        get => _curveStatusText;
        private set => SetField(ref _curveStatusText, value);
    }

    public IReadOnlyList<string> CurveKindOptions { get; } =
    [
        AppStrings.Text("AccessoryThermalCurveFan"),
        AppStrings.Text("AccessoryThermalCurvePump"),
    ];

    public int SelectedCurveKindIndex
    {
        get => _selectedCurveKindIndex;
        set => SetField(ref _selectedCurveKindIndex, Math.Clamp(value, 0, 1));
    }

    public double PumpBrightness
    {
        get => _pumpBrightness;
        set
        {
            if (!SetField(ref _pumpBrightness, Math.Clamp(value, 0, 100))) return;
            PropertyChanged?.Invoke(this, new(nameof(PumpBrightnessText)));
        }
    }

    public string PumpBrightnessText => $"{Math.Round(PumpBrightness)}";

    public double FanBrightness
    {
        get => _fanBrightness;
        set
        {
            if (!SetField(ref _fanBrightness, Math.Clamp(value, 0, 100))) return;
            PropertyChanged?.Invoke(this, new(nameof(FanBrightnessText)));
        }
    }

    public string FanBrightnessText => $"{Math.Round(FanBrightness)}";

    private RazerThermalChannelKind SelectedCurveKind =>
        SelectedCurveKindIndex == 1 ? RazerThermalChannelKind.Pump : RazerThermalChannelKind.Fan;
    public IReadOnlyList<string> ModeOptions =>
    [
        AppStrings.Text("CoolingPadCurveManual"),
        AppStrings.Text("CoolingPadModeQuiet"),
        AppStrings.Text("CoolingPadModeBalanced"),
        AppStrings.Text("CoolingPadModePerformance"),
    ];
    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set => SetField(ref _selectedModeIndex, Math.Clamp(value, 0, 3));
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            _service ??= await RazerThermalAccessoryService.ConnectAsync(
                _productId, _diagnostic, cancellationToken);
            if (_service is null)
            {
                IsConnected = false;
                Channels.Clear();
                StatusText = AppStrings.Text("CoolingPadStatusNotConnected");
                ErrorText = $"No control channel found for {_productId:X4}.";
                return;
            }

            var state = await _service.ReadStateAsync(cancellationToken);
            Name = state.Name;
            IsConnected = state.Channels.Any(channel => channel.ReadError is null);
            StatusText = AppStrings.Text(IsConnected ? "CoolingPadStatusConnected" : "DiagnosticProtocolFailedStatus");
            CpuTemperatureText = state.CpuTemperature is { } cpu ? $"{cpu:0} °C" : "--";
            GpuTemperatureText = state.GpuTemperature is { } gpu ? $"{gpu:0} °C" : "--";
            ErrorText = state.Error ?? string.Empty;
            SyncChannels(state.Channels);
            if (!IsConnected)
            {
                await _service.DisposeAsync();
                _service = null;
                return;
            }
            await RefreshHanboTemperaturesAsync(cancellationToken);
            if (ShowLighting)
            {
                try
                {
                    var (pump, fan) = await _service.ReadHanboLedBrightnessAsync(cancellationToken);
                    PumpBrightness = pump;
                    FanBrightness = fan;
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"Hanbo LED brightness unavailable: {exception.Message}");
                }
            }
            if (ShowCurve)
            {
                await RefreshCurveAsync(cancellationToken);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            IsConnected = false;
            Channels.Clear();
            ErrorText = exception.Message;
            StatusText = AppStrings.Text("CoolingPadStatusNotConnected");
            if (_service is { } service)
            {
                _service = null;
                await service.DisposeAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshHanboTemperaturesAsync(CancellationToken cancellationToken)
    {
        if (!IsHanbo || _service is null || _performanceMonitor is null)
        {
            return;
        }

        try
        {
            var (cpu, gpu) = await _performanceMonitor
                .SampleTemperaturesAsync(includeCpu: true, includeGpu: true, cancellationToken);
            CpuTemperatureText = cpu is { } cpuValue ? $"{cpuValue:0} °C" : "--";
            GpuTemperatureText = gpu is { } gpuValue ? $"{gpuValue:0} °C" : "--";
            if (cpu is { } cpuCelsius && gpu is { } gpuCelsius)
            {
                await _service
                    .SetHanboCpuGpuTemperatureAsync(cpuCelsius, gpuCelsius, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Hanbo CPU/GPU temperature unavailable: {exception.Message}");
        }
    }

    [NotProfileScoped]
    internal async Task ApplyLightingAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !ShowLighting) return;
        try
        {
            await _service
                .SetHanboLedBrightnessAsync(
                    RazerThermalChannelKind.Pump,
                    (int)Math.Round(PumpBrightness),
                    cancellationToken);
            await _service
                .SetHanboLedBrightnessAsync(
                    RazerThermalChannelKind.Fan,
                    (int)Math.Round(FanBrightness),
                    cancellationToken);
            ErrorText = string.Empty;
            StatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
    }

    [NotProfileScoped]
    internal async Task ApplyChannelAsync(
        RazerThermalChannelRowViewModel row,
        CancellationToken cancellationToken)
    {
        if (_service is null || IsBusy || !Channels.Contains(row)) return;
        try
        {
            if (IsPwm)
            {
                await _service.SetPwmSpeedAsync(
                    checked((byte)row.Index),
                    (int)Math.Round(row.Target),
                    cancellationToken);
            }
            else
            {
                var mode = SelectedModeIndex;
                var speed = mode switch
                {
                    1 => 20,
                    2 => 50,
                    3 => 80,
                    _ => (int)Math.Round(row.Target),
                };
                await _service.SetHanboModeAsync(
                    row.Kind,
                    mode,
                    speed,
                    cancellationToken);
            }

            await RefreshAsync(cancellationToken);
            if (Channels.Contains(row) && string.IsNullOrEmpty(row.StatusText))
                row.ApplyStatus(AppStrings.Text("BlackSharkSaved"));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            row.Update(RazerThermalChannel.Unavailable(row.Index, row.Name, row.Kind, exception.Message));
            ErrorText = exception.Message;
        }
    }

    internal async Task RefreshCurveAsync(CancellationToken cancellationToken = default)
    {
        if (!ShowCurve || _service is null)
        {
            return;
        }

        try
        {
            var points = await _service.ReadHanboCurveAsync(
                SelectedCurveKind,
                cancellationToken);
            CurvePoints.Clear();
            for (var index = 0; index < points.Count; index++)
            {
                CurvePoints.Add(new RazerThermalCurvePointViewModel(index + 1, points[index]));
            }

            CurveStatusText = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            CurveStatusText = exception.Message;
        }
        finally
        {
            OnPropertyChanged(nameof(CanEditCurve));
        }
    }

    [NotProfileScoped]
    internal async Task ApplyCurveAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditCurve || _service is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var temperatures = CurvePoints
                .Select(point => checked((byte)Math.Clamp(point.Temperature, 0, 100)))
                .ToArray();
            if (temperatures.Length != RazerThermalAccessoryProtocol.CurvePointCount)
            {
                throw new InvalidOperationException(
                    $"A Hanbo curve needs {RazerThermalAccessoryProtocol.CurvePointCount} points.");
            }
            for (var index = 1; index < temperatures.Length; index++)
            {
                if (temperatures[index] <= temperatures[index - 1])
                {
                    throw new InvalidOperationException(
                        "Hanbo curve temperatures must be strictly increasing.");
                }
            }

            await _service.SetHanboCurveAsync(
                SelectedCurveKind,
                temperatures,
                cancellationToken);
            CurveStatusText = AppStrings.Text("BlackSharkSaved");
            await RefreshCurveAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            CurveStatusText = exception.Message;
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SyncChannels(IReadOnlyList<RazerThermalChannel> channels)
    {
        var existing = Channels.ToDictionary(row => (row.Index, row.Kind));
        Channels.Clear();
        foreach (var channel in channels)
        {
            if (existing.TryGetValue((channel.Index, channel.Kind), out var row))
            {
                row.Update(channel);
                Channels.Add(row);
            }
            else
            {
                Channels.Add(new RazerThermalChannelRowViewModel(
                    channel,
                    IsPwm,
                    ApplyChannelAsync));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is { } service)
        {
            await service.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}
