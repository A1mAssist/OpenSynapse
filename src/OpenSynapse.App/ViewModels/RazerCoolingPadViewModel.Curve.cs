using Microsoft.UI.Xaml;
using System.Collections.ObjectModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private DispatcherTimer? _curveTimer;
    private bool _curveTickRunning;
    private bool _disposed;
    private bool _curveActive;
    private bool _hyperBoostActive;
    private IReadOnlyList<HyperBoostFanStep> _hyperBoostTable = [];
    private RazerCoolingPadCoolingMode? _hyperBoostPreviousMode;
    private int? _hyperBoostLastRpm;
    private int _curveGeneration;
    private CancellationTokenSource? _curveCancellation;
    private Task _curveTask = Task.CompletedTask;
    private RazerCoolingPadCurveMode _activeCurveMode;
    private RazerCoolingPadTemperatureSource _activeCurveSource;
    private int _selectedCurveModeIndex;
    private int _selectedCurveSourceIndex;
    private int? _lastCurveRpm;
    private string _curveStatusText = string.Empty;
    private List<RazerCoolingPadCurve.Point> _activeCustomCurve = [];
    private readonly ObservableCollection<CoolingPadCurvePointViewModel> _customCurvePoints =
        CreateDefaultCurvePoints();

    public Visibility CurveVisibility =>
        IsConnected && _performanceMonitor is not null ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> CurveModeOptions =>
    [
        AppStrings.Text("CoolingPadCurveManual"),
        AppStrings.Text("CoolingPadCurveQuiet"),
        AppStrings.Text("CoolingPadCurveBalanced"),
        AppStrings.Text("CoolingPadCurvePerformance"),
        AppStrings.Text("CoolingPadCurveCustom"),
    ];

    public IReadOnlyList<string> CurveSourceOptions =>
    [
        AppStrings.Text("CoolingPadCurveSourceCpu"),
        AppStrings.Text("CoolingPadCurveSourceGpu"),
        AppStrings.Text("CoolingPadCurveSourceBoth"),
    ];

    public int SelectedCurveModeIndex
    {
        get => _selectedCurveModeIndex;
        set
        {
            if (SetField(ref _selectedCurveModeIndex, Math.Clamp(value, 0, 4)))
            {
                OnPropertyChanged(nameof(CanApplyCurve));
                OnPropertyChanged(nameof(CustomCurveVisibility));
            }
        }
    }

    public IReadOnlyList<CoolingPadCurvePointViewModel> CustomCurvePoints => _customCurvePoints;

    public Visibility CustomCurveVisibility =>
        _selectedCurveModeIndex == 4 ? Visibility.Visible : Visibility.Collapsed;

    public int SelectedCurveSourceIndex
    {
        get => _selectedCurveSourceIndex;
        set
        {
            if (SetField(ref _selectedCurveSourceIndex, Math.Clamp(value, 0, 2)))
            {
                _lastCurveRpm = null;
            }
        }
    }

    public string CurveStatusText => _curveStatusText;

    public bool CanApplyCurve => IsConnected && !IsBusy && !_disposed;

    private static ObservableCollection<CoolingPadCurvePointViewModel> CreateDefaultCurvePoints()
    {
        var points = RazerCoolingPadCurve.CpuPoints(RazerCoolingPadCurveMode.Balanced);
        var rows = new ObservableCollection<CoolingPadCurvePointViewModel>();
        foreach (var point in points)
        {
            rows.Add(new CoolingPadCurvePointViewModel(point.Celsius, point.Rpm));
        }

        while (rows.Count < 5)
        {
            rows.Add(new CoolingPadCurvePointViewModel());
        }

        return rows;
    }

    /// <summary>Steps the editable breakpoints; CPU+GPU uses the higher temperature.</summary>
    private int? CustomTargetRpm(
        RazerCoolingPadTemperatureSource source,
        double? cpuCelsius,
        double? gpuCelsius)
    {
        var celsius = source switch
        {
            RazerCoolingPadTemperatureSource.Cpu => cpuCelsius,
            RazerCoolingPadTemperatureSource.Gpu => gpuCelsius,
            RazerCoolingPadTemperatureSource.CpuAndGpu when
                cpuCelsius is { } cpu && gpuCelsius is { } gpu => Math.Max(cpu, gpu),
            _ => null,
        };
        return celsius is { } value
            ? RazerCoolingPadCurve.Step(_activeCustomCurve.ToArray(), value)
            : null;
    }

    [ProfileSetting("coolingpad.fan-curve", DeviceCategory.CoolingPad, powerScoped: true)]
    public async Task ApplyCurveAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyCurve)
        {
            return;
        }

        if ((_performanceMonitor is null && SelectedCurveModeIndex != 0) || _service is null)
        {
            SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
            return;
        }

        var customPoints = SelectedCurveModeIndex == 4 ? ReadCustomCurvePoints() : null;
        if (SelectedCurveModeIndex == 4 && customPoints is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _curveTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !IsConnected) return;
            if (_hyperBoostActive) await ExitHyperBoostTakeoverAsync();
            if (SelectedCurveModeIndex == 0)
            {
                StopCurveAndSelectManual();
                return;
            }
            // Leave the HyperBoost watcher running even if switching the curve fails.
            _curveActive = false;
            var previous = await ReadCoolingModeOrDefaultAsync(cancellationToken);
            _activeCurveMode = SelectedCurveModeIndex == 4
                ? RazerCoolingPadCurveMode.Balanced
                : (RazerCoolingPadCurveMode)(SelectedCurveModeIndex - 1);
            _activeCurveSource = (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex;
            await _service.SetSmartModeAsync(
                SelectedCurveModeIndex == 4
                    ? RazerCoolingPadSmartMode.Balanced
                    : (RazerCoolingPadSmartMode)(SelectedCurveModeIndex + 2),
                cancellationToken);
            ClearDeviceTarget();
            if (!await SaveProfileAsync(profile =>
                {
                    profile.FanMode = SelectedCurveModeIndex == 4 ? "Custom" : _activeCurveMode.ToString();
                    profile.FanTargetRpm = null;
                    profile.FanCurve = customPoints is null
                        ? CreateCurveProfile(SelectedCurveSourceIndex)
                        : CreateCustomCurveProfile(SelectedCurveSourceIndex, customPoints);
                }, cancellationToken))
            {
                await RestoreCoolingModeAsync(previous, CancellationToken.None);
                SelectedCurveModeIndex = previous is { ModeId: 3 or 4 or 5 } state
                    ? state.ModeId - 2
                    : 0;
                SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", "profile save failed"));
                return;
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
            return;
        }

        finally { IsBusy = false; }

        if (_disposed || !IsConnected || cancellationToken.IsCancellationRequested) return;
        _curveActive = true;
        _activeCustomCurve = customPoints ?? [];
        _curveCancellation ??= new CancellationTokenSource();
        _lastCurveRpm = null;
        EnsureCurveTimer();
        _curveTimer!.Start();
        SetCurveStatus(AppStrings.FormatText(
            "CoolingPadCurveApplied",
            CurveModeOptions[SelectedCurveModeIndex]));
        await CurveTickAsync(cancellationToken);
    }

    /// <summary>Validates the editable rows and returns the sorted breakpoints.</summary>
    private List<RazerCoolingPadCurve.Point>? ReadCustomCurvePoints()
    {
        var points = _customCurvePoints
            .Where(point => point.IsUsed)
            .Select(point => new RazerCoolingPadCurve.Point(point.Celsius, point.Rpm))
            .OrderBy(point => point.Celsius)
            .ToList();
        if (points.Count < 2)
        {
            SetCurveStatus(AppStrings.Text("CoolingPadCurveCustomTooFew"));
            return null;
        }

        for (var index = 1; index < points.Count; index++)
        {
            if (points[index].Celsius == points[index - 1].Celsius)
            {
                SetCurveStatus(AppStrings.Text("CoolingPadCurveCustomDuplicate"));
                return null;
            }
        }

        return points;
    }

    private void EnsureCurveTimer()
    {
        if (_curveTimer is not null)
        {
            return;
        }

        _curveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _curveTimer.Tick += async (_, _) => await CurveTickAsync(CancellationToken.None);
    }

    private Task CurveTickAsync(CancellationToken cancellationToken)
    {
        if (_curveTickRunning) return Task.CompletedTask;
        return _curveTask = RunCurveTickAsync(cancellationToken);
    }

    private async Task RunCurveTickAsync(CancellationToken cancellationToken)
    {
        if (_disposed || IsBusy || !IsReady ||
            _service is null ||
            _performanceMonitor is null ||
            _curveCancellation is null || _curveCancellation.IsCancellationRequested ||
            _curveTimer is not { IsEnabled: true })
        {
            return;
        }

        _curveTickRunning = true;
        var generation = _curveGeneration;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _curveCancellation.Token);
        cancellationToken = linked.Token;
        try
        {
            // HyperBoost owns the pad while the EC runs that preset. It replaces any
            // user curve, which is restored from the saved mode when the preset leaves.
            var table = HyperBoostTable();
            if (table.Count > 0)
            {
                await RunHyperBoostTickAsync(table, cancellationToken);
                return;
            }
            if (_hyperBoostActive)
            {
                await ExitHyperBoostTakeoverAsync();
            }
            if (!_curveActive)
            {
                return;
            }

            var source = _activeCurveSource;
            var (cpu, gpu) = await _performanceMonitor.SampleTemperaturesAsync(
                includeCpu: source != RazerCoolingPadTemperatureSource.Gpu,
                includeGpu: source != RazerCoolingPadTemperatureSource.Cpu,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || generation != _curveGeneration || !IsConnected) return;
            var target = _activeCustomCurve.Count > 0
                ? CustomTargetRpm(source, cpu, gpu)
                : RazerCoolingPadCurve.TargetRpm(
                    _activeCurveMode,
                    source,
                    cpu,
                    gpu);
            if (target is not { } rpm)
            {
                SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                return;
            }

            var targetRpm = RazerCoolingPadProtocol.QuantizeTargetRpm(rpm);
            if (_lastCurveRpm == targetRpm)
            {
                return;
            }

            var confirmed = await _service.SetCurveSpeedAsync(rpm, cancellationToken);
            if (_disposed || generation != _curveGeneration) return;
            _lastCurveRpm = confirmed;
            UpdateDeviceTarget(confirmed);
            SetCurveStatus(AppStrings.FormatText(
                "CoolingPadCurveActive",
                CurveModeOptions[SelectedCurveModeIndex],
                confirmed));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // A background sampler must never take the app down.
            if (_disposed || generation != _curveGeneration) return;
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
        }
        finally
        {
            _curveTickRunning = false;
        }
    }

    private IReadOnlyList<HyperBoostFanStep> HyperBoostTable()
    {
        var mode = _getBladePerformanceMode?.Invoke();
        if (mode == BladePerformanceMode.Hyperboost)
        {
            return _hyperBoostActive
                ? _hyperBoostTable
                : HyperBoostFanTables.For(_getBladeProductId?.Invoke() ?? 0);
        }

        // A failed thermal read must not hand the pad back mid-preset.
        return mode is null && _hyperBoostActive ? _hyperBoostTable : [];
    }

    private async Task RunHyperBoostTickAsync(
        IReadOnlyList<HyperBoostFanStep> table,
        CancellationToken cancellationToken)
    {
        if (!_hyperBoostActive)
        {
            _curveActive = false;
            _selectedCurveModeIndex = 0;
            _lastCurveRpm = null;
            OnPropertyChanged(nameof(SelectedCurveModeIndex));
            _hyperBoostPreviousMode = await ReadCoolingModeOrDefaultAsync(cancellationToken);
            _hyperBoostActive = true;
            _hyperBoostTable = table;
            _hyperBoostLastRpm = null;
        }

        var (cpu, gpu) = await _performanceMonitor!.SampleTemperaturesAsync(
            includeCpu: true, includeGpu: true, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_hyperBoostActive || _service is null)
        {
            return;
        }

        var rpm = HyperBoostFanTables.SelectRpm(table, cpu, gpu, _hyperBoostLastRpm);
        var targetRpm = rpm > 0
            ? RazerCoolingPadProtocol.QuantizeTargetRpm(rpm)
            : 0;
        if (targetRpm > 0 && targetRpm != _hyperBoostLastRpm)
        {
            var confirmed = await _service.SetCurveSpeedAsync(rpm, cancellationToken);
            if (_disposed || !_hyperBoostActive || cancellationToken.IsCancellationRequested) return;
            _hyperBoostLastRpm = confirmed;
            UpdateDeviceTarget(confirmed);
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveActive", "HyperBoost", confirmed));
        }
    }

    /// <summary>A manual apply or the preset leaving must hand the pad back to its own mode.</summary>
    private async Task ExitHyperBoostTakeoverAsync()
    {
        _hyperBoostActive = false;
        _hyperBoostTable = [];
        var previous = _hyperBoostPreviousMode;
        _hyperBoostPreviousMode = null;
        _hyperBoostLastRpm = null;
        await RestoreCoolingModeAsync(previous, CancellationToken.None);
        SetCurveStatus(string.Empty);
    }

    private void StopCurveTimer()
    {
        ++_curveGeneration;
        _curveActive = false;
        _activeCustomCurve = [];
        _curveTimer?.Stop();
        _curveCancellation?.Cancel();
        _curveCancellation?.Dispose();
        _curveCancellation = null;
    }

    private void StopCurveAndSelectManual()
    {
        // A pending temperature sample must not start another write while we drain the tick.
        ++_curveGeneration;
        _curveActive = false;
        _selectedCurveModeIndex = 0;
        _lastCurveRpm = null;
        _activeCustomCurve = [];
        OnPropertyChanged(nameof(SelectedCurveModeIndex));
        OnPropertyChanged(nameof(CustomCurveVisibility));
        OnPropertyChanged(nameof(CanApplyCurve));
        SetCurveStatus(AppStrings.Text("CoolingPadCurveManualStatus"));
    }

    private void SetCurveStatus(string text)
    {
        _curveStatusText = text;
        OnPropertyChanged(nameof(CurveStatusText));
    }
}
