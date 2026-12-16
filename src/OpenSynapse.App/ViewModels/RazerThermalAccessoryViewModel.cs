using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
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
    public string ModeText => IsPwm
        ? _mode switch
        {
            RazerThermalAccessoryProtocol.PwmModeManual => AppStrings.Text("CoolingPadCurveManual"),
            RazerThermalAccessoryProtocol.PwmModeQuiet => AppStrings.Text("CoolingPadModeQuiet"),
            RazerThermalAccessoryProtocol.PwmModeNormal => AppStrings.Text("AccessoryThermalModeNormal"),
            RazerThermalAccessoryProtocol.PwmModePerformance => AppStrings.Text("CoolingPadModePerformance"),
            _ => string.Empty,
        }
        : _mode switch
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
    internal RazerThermalCurvePointViewModel(
        int index,
        byte temperature,
        bool isPwm,
        byte dutyPercent = 0)
    {
        Index = index;
        Temperature = temperature;
        DutyPercent = dutyPercent;
        IsPwm = isPwm;
    }

    public int Index { get; }
    public int Temperature { get; set; }
    public int DutyPercent { get; set; }
    public bool IsPwm { get; }
    public Visibility DutyVisibility => IsPwm ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// Standalone thermal accessory page for the Hanbo AIO and the PWM PC fan
/// controller. Hanbo curves are stored by the pump/fan. For 0F3C the vendor
/// application executes each port's curve on the host, so the page edits and
/// persists a host runtime configuration and replays it per device profile.
/// </summary>
public sealed class RazerThermalAccessoryViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly string[] PwmModeNames =
        ["QUIET", "NORMAL", "PERFORMANCE", "MANUAL", "ADVANCED"];

    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly IPerformanceMonitor? _performanceMonitor;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly Func<string>? _deviceKeyProvider;
    private readonly Func<CancellationToken, ValueTask<double?>>? _cpuSampler;
    private readonly Func<ushort, Action<string>?, CancellationToken, Task<RazerThermalAccessoryService?>> _connect;
    private RazerThermalAccessoryService? _service;
    private RazerPwmThermalRuntime? _pwmRuntime;
    private readonly bool _ownsPwmRuntime;
    private ThermalProfileSettings _pwmDraft = RazerPwmThermalDefaults.Create();
    private bool _pwmHasPersistedSettings;
    private bool _pwmUiInitialized;
    private bool _loadingPwmUi;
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
    private int _selectedPortIndex;
    private bool _isPortLinked;
    private bool _isIndicatorEnabled = true;
    private double _manualDutyPercent = RazerPwmThermalDefaults.DefaultManualDutyPercent;
    private double _pumpBrightness = 100;
    private double _fanBrightness = 100;

    internal RazerThermalAccessoryViewModel(
        ushort productId,
        Action<string>? diagnostic = null,
        IPerformanceMonitor? performanceMonitor = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null,
        Func<string>? deviceKeyProvider = null,
        Func<CancellationToken, ValueTask<double?>>? cpuSampler = null,
        Func<ushort, Action<string>?, CancellationToken, Task<RazerThermalAccessoryService?>>? connect = null,
        RazerPwmThermalRuntime? pwmRuntime = null)
    {
        _productId = productId;
        _diagnostic = diagnostic;
        _performanceMonitor = performanceMonitor;
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        _deviceKeyProvider = deviceKeyProvider;
        _cpuSampler = cpuSampler;
        _pwmRuntime = pwmRuntime;
        _ownsPwmRuntime = pwmRuntime is null;
        _connect = connect ?? ((pid, log, token) =>
            RazerThermalAccessoryService.ConnectAsync(pid, log, token));
        PortOptions = Enumerable.Range(1, RazerPwmThermalDefaults.PortCount)
            .Select(index => $"{AppStrings.Text("AccessoryThermalCurveFan")} {index}")
            .ToArray();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RazerThermalChannelRowViewModel> Channels { get; } = new();
    public ObservableCollection<RazerThermalCurvePointViewModel> CurvePoints { get; } = new();
    public IReadOnlyList<string> PortOptions { get; }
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
    public bool ShowModes => IsHanbo || IsPwm;
    public bool ShowCurve => IsHanbo || IsPwm;
    public bool ShowCurveKind => IsHanbo;
    public bool ShowPwmEditor => IsPwm;
    public bool ShowLighting => IsHanbo;
    public bool CanEditCurve => ShowCurve && IsConnected && !IsBusy;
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

    public int SelectedPortIndex
    {
        get => _selectedPortIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, RazerPwmThermalDefaults.PortCount - 1);
            if (_selectedPortIndex == clamped) return;
            if (IsPwm && !_loadingPwmUi)
            {
                // Keep the old active port while linked normalization copies
                // its just-edited values to every port; only then select the
                // newly previewed port so its stale values cannot overwrite
                // the edit.
                CaptureSelectedPortFromUi();
                if (_pwmDraft.PortsLinked == true)
                    _pwmDraft = RazerPwmThermalDefaults.Normalize(_pwmDraft);
                _pwmDraft.ActivePort = clamped + 1;
            }
            _selectedPortIndex = clamped;
            OnPropertyChanged();
            if (IsPwm && !_loadingPwmUi) LoadPwmSettings(_pwmDraft);
        }
    }

    public bool IsPortLinked
    {
        get => _isPortLinked;
        set
        {
            if (!SetField(ref _isPortLinked, value)) return;
            _pwmDraft.PortsLinked = value;
            if (IsPwm && value && !_loadingPwmUi)
            {
                CaptureSelectedPortFromUi();
                _pwmDraft = RazerPwmThermalDefaults.Normalize(_pwmDraft);
                LoadPwmSettings(_pwmDraft);
            }
        }
    }

    public bool IsIndicatorEnabled
    {
        get => _isIndicatorEnabled;
        set => SetField(ref _isIndicatorEnabled, value);
    }

    public double ManualDutyPercent
    {
        get => _manualDutyPercent;
        set
        {
            if (!SetField(ref _manualDutyPercent,
                    double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0)) return;
            OnPropertyChanged(nameof(ManualDutyText));
        }
    }

    public string ManualDutyText => $"{Math.Round(ManualDutyPercent)}%";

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

    public IReadOnlyList<string> ModeOptions => IsPwm
        ? new[]
        {
            AppStrings.Text("CoolingPadModeQuiet"),
            AppStrings.Text("AccessoryThermalModeNormal"),
            AppStrings.Text("CoolingPadModePerformance"),
            AppStrings.Text("CoolingPadCurveManual"),
            AppStrings.Text("AccessoryThermalModeAdvanced"),
        }
        : new[]
        {
            AppStrings.Text("CoolingPadCurveManual"),
            AppStrings.Text("CoolingPadModeQuiet"),
            AppStrings.Text("CoolingPadModeBalanced"),
            AppStrings.Text("CoolingPadModePerformance"),
        };

    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set => SetField(ref _selectedModeIndex, Math.Clamp(value, 0, IsPwm ? 4 : 3));
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            RazerThermalState state;
            var createdRuntime = false;
            if (IsPwm)
            {
                if (_pwmRuntime is null)
                {
                    _service ??= await _connect(_productId, _diagnostic, cancellationToken);
                    if (_service is null)
                    {
                        ApplyDisconnected($"No control channel found for {_productId:X4}.");
                        return;
                    }
                    createdRuntime = EnsurePwmRuntime();
                }
                state = await _pwmRuntime!.ReadStateAsync(cancellationToken);
            }
            else
            {
                _service ??= await _connect(_productId, _diagnostic, cancellationToken);
                if (_service is null)
                {
                    ApplyDisconnected($"No control channel found for {_productId:X4}.");
                    return;
                }
                state = await _service.ReadStateAsync(cancellationToken);
            }

            ApplyThermalState(state);
            if (!IsConnected)
            {
                await DisposeControlSessionAsync();
                return;
            }

            if (IsPwm)
            {
                var runtime = _pwmRuntime!;
                if (createdRuntime && _pwmHasPersistedSettings)
                {
                    try
                    {
                        await runtime.ApplySettingsAsync(_pwmDraft, cancellationToken);
                        _pwmDraft = await runtime.GetSettingsAsync(cancellationToken);
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        ErrorText = exception.Message;
                    }
                }
                else if (!_pwmUiInitialized && runtime.HasAppliedSettings)
                {
                    _pwmDraft = await runtime.GetSettingsAsync(cancellationToken);
                    _pwmHasPersistedSettings = true;
                }
                if (!_pwmUiInitialized || createdRuntime)
                {
                    _pwmUiInitialized = true;
                    LoadPwmSettings(_pwmDraft);
                }
            }
            else
            {
                await RefreshHanboTemperaturesAsync(cancellationToken);
                if (ShowLighting && _service is { } ledService)
                {
                    try
                    {
                        var (pump, fan) = await ledService.ReadHanboLedBrightnessAsync(cancellationToken);
                        PumpBrightness = pump;
                        FanBrightness = fan;
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        _diagnostic?.Invoke($"Hanbo LED brightness unavailable: {exception.Message}");
                    }
                }
                if (ShowCurve) await RefreshCurveAsync(cancellationToken);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ApplyDisconnected(exception.Message);
            await DisposeControlSessionAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyThermalState(RazerThermalState state)
    {
        Name = state.Name;
        IsConnected = state.Channels.Any(channel => channel.ReadError is null);
        StatusText = AppStrings.Text(
            IsConnected ? "CoolingPadStatusConnected" : "DiagnosticProtocolFailedStatus");
        CpuTemperatureText = state.CpuTemperature is { } cpu ? $"{cpu:0} °C" : "--";
        GpuTemperatureText = state.GpuTemperature is { } gpu ? $"{gpu:0} °C" : "--";
        ErrorText = state.Error ?? string.Empty;
        SyncChannels(state.Channels);
    }

    private void ApplyDisconnected(string error)
    {
        IsConnected = false;
        Channels.Clear();
        ErrorText = error;
        StatusText = AppStrings.Text("CoolingPadStatusNotConnected");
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
                    .SetHanboCpuGpuTemperatureAsync(cpuCelsius, gpuCelsius, cancellationToken);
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
        if (IsBusy || !Channels.Contains(row)) return;
        if (!IsPwm && _service is null) return;
        if (IsPwm && _pwmRuntime is null && _service is null) return;
        try
        {
            if (IsPwm)
            {
                if (_pwmRuntime is null) _ = EnsurePwmRuntime();
                var actual = await _pwmRuntime!.SetManualRpmAsync(
                    checked((byte)row.Index),
                    (int)Math.Round(row.Target),
                    cancellationToken);
                _ = actual;
                _pwmDraft = await _pwmRuntime.GetSettingsAsync(cancellationToken);
                LoadPwmSettings(_pwmDraft);
                await RefreshPwmTelemetryAsync(cancellationToken);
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
                await _service!.SetHanboModeAsync(
                    row.Kind,
                    mode,
                    speed,
                    cancellationToken);
                await RefreshAsync(cancellationToken);
            }
            if (Channels.Contains(row) && string.IsNullOrEmpty(row.StatusText))
                row.ApplyStatus(AppStrings.Text("BlackSharkSaved"));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            if (IsPwm)
            {
                await RefreshPwmTelemetryAsync(CancellationToken.None);
                ErrorText = exception.Message;
                row.ApplyStatus(exception.Message);
            }
            else
            {
                row.Update(RazerThermalChannel.Unavailable(row.Index, row.Name, row.Kind, exception.Message));
            }
        }
    }

    private async Task RefreshPwmTelemetryAsync(CancellationToken cancellationToken)
    {
        if (_pwmRuntime is null) return;
        try
        {
            var state = await _pwmRuntime.ReadStateAsync(cancellationToken);
            ApplyThermalState(state);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
    }

    internal async Task RefreshCurveAsync(CancellationToken cancellationToken = default)
    {
        if (!ShowCurve || _service is null || IsPwm)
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
                CurvePoints.Add(new RazerThermalCurvePointViewModel(
                    index + 1, points[index], isPwm: false));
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
        if (!CanEditCurve) return;
        if (IsPwm)
        {
            if (_pwmRuntime is null) return;
            await ApplyPwmSettingsAsync(cancellationToken);
            return;
        }
        if (_service is null) return;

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

    [NotProfileScoped]
    internal async Task ApplyPersistedThermalAsync(
        ThermalProfileSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (!IsPwm) return;
        ThermalProfileSettings normalized;
        try
        {
            normalized = RazerPwmThermalDefaults.Normalize(settings);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            return;
        }

        _pwmHasPersistedSettings = true;
        if (_pwmRuntime is null)
        {
            _pwmDraft = normalized;
            LoadPwmSettings(_pwmDraft);
            return;
        }
        try
        {
            await _pwmRuntime.ApplySettingsAsync(normalized, cancellationToken);
            _pwmDraft = await _pwmRuntime.GetSettingsAsync(cancellationToken);
            _pwmUiInitialized = true;
            LoadPwmSettings(_pwmDraft);
            CurveStatusText = string.Empty;
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            CurveStatusText = exception.Message;
        }
    }

    [NotProfileScoped]
    private async Task ApplyPwmSettingsAsync(CancellationToken cancellationToken)
    {
        if (_pwmRuntime is null) return;
        IsBusy = true;
        try
        {
            CaptureSelectedPortFromUi();
            var target = RazerPwmThermalDefaults.Normalize(_pwmDraft);
            var saved = await _pwmRuntime.ApplySettingsAndPersistAsync(
                target,
                token => PeripheralProfileStore.SaveAsync(
                    _getProfile?.Invoke(),
                    _saveProfile,
                    DeviceKey,
                    device => device.Thermal = RazerPwmThermalDefaults.Normalize(target),
                    token),
                cancellationToken);
            if (!saved)
            {
                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            _pwmDraft = await _pwmRuntime.GetSettingsAsync(cancellationToken);
            _pwmHasPersistedSettings = true;
            _pwmUiInitialized = true;
            LoadPwmSettings(_pwmDraft);
            ErrorText = string.Empty;
            CurveStatusText = AppStrings.Text("BlackSharkSaved");
            await RefreshPwmTelemetryAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            var message = exception.Message;
            if (_pwmRuntime is not null)
            {
                try
                {
                    _pwmDraft = await _pwmRuntime.GetSettingsAsync(CancellationToken.None);
                    LoadPwmSettings(_pwmDraft);
                }
                catch (Exception readException) when (IsExpected(readException))
                {
                    _diagnostic?.Invoke(
                        $"PWM settings reload after save failure failed: {readException.Message}");
                }
                await RefreshPwmTelemetryAsync(CancellationToken.None);
            }
            ErrorText = message;
            CurveStatusText = message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool EnsurePwmRuntime()
    {
        if (_pwmRuntime is not null) return false;
        Func<CancellationToken, ValueTask<double?>>? sampler = _cpuSampler;
        if (sampler is null && _performanceMonitor is not null)
        {
            var monitor = _performanceMonitor;
            sampler = async token =>
            {
                var (cpu, _) = await monitor
                    .SampleTemperaturesAsync(includeCpu: true, includeGpu: false, token);
                return cpu;
            };
        }
        _pwmRuntime = new RazerPwmThermalRuntime(
            _service ?? throw new InvalidOperationException("PWM control channel is not connected."),
            sampler,
            diagnostic: _diagnostic);
        return true;
    }

    private void LoadPwmSettings(ThermalProfileSettings source)
    {
        _loadingPwmUi = true;
        try
        {
            _pwmDraft = RazerPwmThermalDefaults.Normalize(source);
            _selectedPortIndex = Math.Clamp(
                _pwmDraft.ActivePort.GetValueOrDefault(1) - 1, 0, RazerPwmThermalDefaults.PortCount - 1);
            _isPortLinked = _pwmDraft.PortsLinked == true;
            var port = RazerPwmThermalDefaults.PortSettings(_pwmDraft, _selectedPortIndex + 1);
            _selectedModeIndex = Math.Max(
                0, Array.IndexOf(PwmModeNames, port.Mode ?? RazerPwmThermalDefaults.DefaultMode));
            _isIndicatorEnabled = port.IndicatorEnabled != false;
            _manualDutyPercent = port.ManualDutyPercent ?? RazerPwmThermalDefaults.DefaultManualDutyPercent;
            CurvePoints.Clear();
            for (var index = 0; index < port.Curve!.Count; index++)
            {
                var point = port.Curve[index];
                CurvePoints.Add(new RazerThermalCurvePointViewModel(
                    index + 1,
                    checked((byte)Math.Clamp(point.TemperatureCelsius, 0, 100)),
                    isPwm: true,
                    checked((byte)Math.Clamp(point.DutyPercent, 0, 100))));
            }
        }
        finally
        {
            _loadingPwmUi = false;
        }
        OnPropertyChanged(string.Empty);
    }

    private void CaptureSelectedPortFromUi()
    {
        if (CurvePoints.Count != RazerPwmThermalDefaults.CurvePointCount)
        {
            throw new InvalidOperationException(
                $"A PWM fan curve needs {RazerPwmThermalDefaults.CurvePointCount} points.");
        }
        _pwmDraft.ActivePort = _selectedPortIndex + 1;
        _pwmDraft.PortsLinked = IsPortLinked;
        var port = RazerPwmThermalDefaults.PortSettings(_pwmDraft, _selectedPortIndex + 1);
        port.Mode = PwmModeNames[Math.Clamp(_selectedModeIndex, 0, PwmModeNames.Length - 1)];
        port.IndicatorEnabled = IsIndicatorEnabled;
        port.ManualDutyPercent = (int)Math.Round(Math.Clamp(ManualDutyPercent, 0, 100));
        port.Curve = CurvePoints.Select(point => new ThermalCurvePointProfile
        {
            TemperatureCelsius = Math.Clamp(point.Temperature, 0, 100),
            DutyPercent = Math.Clamp(point.DutyPercent, 0, 100),
        }).ToList();
    }

    private string DeviceKey => _deviceKeyProvider?.Invoke() ?? $"1532:{_productId:X4}";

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

    private async Task DisposeControlSessionAsync()
    {
        if (IsPwm)
        {
            if (_pwmRuntime is { } runtime && _ownsPwmRuntime)
            {
                _pwmRuntime = null;
                _service = null;
                await runtime.DisposeAsync();
            }
            else if (_pwmRuntime is null && _service is { } service)
            {
                _service = null;
                await service.DisposeAsync();
            }
            return;
        }

        if (_service is { } hanboService)
        {
            _service = null;
            await hanboService.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeControlSessionAsync();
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
