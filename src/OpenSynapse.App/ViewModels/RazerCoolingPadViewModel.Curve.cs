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
    private const int CustomConfirmTimeoutMs = 8000;
    private const int CustomRetryDelayMs = 10000;
    private const int CustomRecheckIntervalMs = 15000;
    private int _pendingCustomTarget;
    private long _pendingCustomTargetAt;
    private long _lastCustomConfirmedAt;
    private int _failedCustomTarget;
    private long _customRetryAfter;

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
        var cpuValid = cpuCelsius is { } cpu && double.IsFinite(cpu) && cpu > 0;
        var gpuValid = gpuCelsius is { } gpu && double.IsFinite(gpu) && gpu > 0;
        double? celsius = source switch
        {
            RazerCoolingPadTemperatureSource.Cpu when cpuValid => cpuCelsius!.Value,
            RazerCoolingPadTemperatureSource.Gpu when gpuValid => gpuCelsius!.Value,
            RazerCoolingPadTemperatureSource.CpuAndGpu when
                cpuValid && gpuValid => Math.Max(cpuCelsius!.Value, gpuCelsius!.Value),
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

        var selectedIndex = SelectedCurveModeIndex;
        var source = (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex;
        IsBusy = true;
        try
        {
            await _curveTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !IsConnected) return;
            if (_hyperBoostActive) await ExitHyperBoostTakeoverAsync();
            if (selectedIndex == 0)
            {
                StopCurveAndSelectManual();
                return;
            }
            // Custom curves are driven entirely by this app. They must not depend on
            // the firmware accepting a Balanced preset before the first target write.
            if (selectedIndex == 4)
            {
                if (_performanceMonitor is null)
                {
                    SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                    return;
                }

                if (!await SaveProfileAsync(profile =>
                    {
                        profile.FanMode = "Custom";
                        profile.FanTargetRpm = null;
                        profile.FanCurve = CreateCustomCurveProfile((int)source, customPoints!);
                    }, cancellationToken))
                {
                    SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", "profile save failed"));
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || !IsConnected) return;
                SetError(string.Empty);
                ActivateCustomCurve(customPoints!, source);
            }
            else
            {
                // Leave the HyperBoost watcher running even if switching the curve fails.
                _curveActive = false;
                var previous = await ReadCoolingModeOrDefaultAsync(cancellationToken);
                _activeCurveMode = (RazerCoolingPadCurveMode)(selectedIndex - 1);
                _activeCurveSource = source;
                await _service.SetSmartModeAsync(
                    (RazerCoolingPadSmartMode)(selectedIndex + 2),
                    cancellationToken);
                ClearDeviceTarget();
                if (!await SaveProfileAsync(profile =>
                    {
                        profile.FanMode = _activeCurveMode.ToString();
                        profile.FanTargetRpm = null;
                        profile.FanCurve = CreateCurveProfile((int)source);
                    }, cancellationToken))
                {
                    await RestoreCoolingModeAsync(previous, CancellationToken.None);
                    SelectedCurveModeIndex = previous is { ModeId: 3 or 4 or 5 } state
                        ? state.ModeId - 2
                        : 0;
                    SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", "profile save failed"));
                    return;
                }
                _activeCustomCurve = [];
                _curveActive = true;
                _lastCurveRpm = null;
                ResetCustomConfirmationState();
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
        _curveCancellation ??= new CancellationTokenSource();
        EnsureCurveTimer();
        _curveTimer!.Start();
        if (selectedIndex != 4)
        {
            SetCurveStatus(AppStrings.FormatText(
                "CoolingPadCurveApplied",
                CurveModeOptions[selectedIndex]));
        }
        await CurveTickAsync(cancellationToken);
    }

    private void ActivateCustomCurve(
        List<RazerCoolingPadCurve.Point> points,
        RazerCoolingPadTemperatureSource source)
    {
        ++_curveGeneration;
        _activeCurveMode = RazerCoolingPadCurveMode.Balanced;
        _activeCurveSource = source;
        _activeCustomCurve = points;
        _curveActive = true;
        ResetCustomConfirmationState();
        ClearDeviceTarget();
        _curveCancellation ??= new CancellationTokenSource();
        EnsureCurveTimer();
        _curveTimer!.Start();
        SetCurveStatus(AppStrings.FormatText("CoolingPadCurveApplied", CurveModeOptions[4]));
    }

    private void ResetCustomConfirmationState()
    {
        _pendingCustomTarget = 0;
        _pendingCustomTargetAt = 0;
        _lastCustomConfirmedAt = 0;
        _failedCustomTarget = 0;
        _customRetryAfter = 0;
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
        var customCurve = _activeCustomCurve.Count > 0;
        if (_disposed || IsBusy || (!IsReady && !customCurve) ||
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

            if (customCurve)
            {
                await RunCustomCurveTickAsync(generation, cancellationToken);
                return;
            }

            var source = _activeCurveSource;
            var (cpu, gpu) = await _performanceMonitor.SampleTemperaturesAsync(
                includeCpu: source != RazerCoolingPadTemperatureSource.Gpu,
                includeGpu: source != RazerCoolingPadTemperatureSource.Cpu,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || generation != _curveGeneration || !IsConnected) return;
            var target = RazerCoolingPadCurve.TargetRpm(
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

    private async Task RunCustomCurveTickAsync(int generation, CancellationToken cancellationToken)
    {
        if (_service is null || _performanceMonitor is null) return;

        var source = _activeCurveSource;
        var target = 0;
        try
        {
            var (cpu, gpu) = await _performanceMonitor.SampleTemperaturesAsync(
                includeCpu: source != RazerCoolingPadTemperatureSource.Gpu,
                includeGpu: source != RazerCoolingPadTemperatureSource.Cpu,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || generation != _curveGeneration || !IsConnected ||
                !_curveActive || _hyperBoostActive || _activeCustomCurve.Count == 0)
            {
                return;
            }

            if (CustomTargetRpm(source, cpu, gpu) is not { } requested)
            {
                SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                return;
            }

            target = RazerCoolingPadProtocol.QuantizeTargetRpm(requested);
            var now = Environment.TickCount64;
            if (_failedCustomTarget == target && now < _customRetryAfter) return;
            _failedCustomTarget = 0;
            _customRetryAfter = 0;

            var write = false;
            if (_pendingCustomTarget != 0)
            {
                // A higher or lower temperature band may supersede a pending target
                // immediately. The same target is only read back, never rewritten.
                write = _pendingCustomTarget != target;
            }
            else if (_lastCurveRpm == target)
            {
                if (now - _lastCustomConfirmedAt < CustomRecheckIntervalMs)
                {
                    SetCurveStatus(AppStrings.FormatText(
                        "CoolingPadCurveActive", CurveModeOptions[4], target));
                    return;
                }
            }
            else
            {
                write = true;
            }

            if (write)
            {
                _pendingCustomTarget = target;
                _pendingCustomTargetAt = now;
                ClearDeviceTarget();
            }

            var actual = await _service.ExchangeCurveTargetAsync(target, write, cancellationToken)
                .ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || generation != _curveGeneration || !IsConnected ||
                !_curveActive || _hyperBoostActive || _activeCustomCurve.Count == 0)
            {
                return;
            }

            now = Environment.TickCount64;
            if (actual == target)
            {
                _pendingCustomTarget = 0;
                _lastCurveRpm = target;
                _lastCustomConfirmedAt = now;
                _failedCustomTarget = 0;
                _customRetryAfter = 0;
                SetError(string.Empty);
                SetReady(true);
                UpdateDeviceTarget(actual);
                SetCurveStatus(AppStrings.FormatText(
                    "CoolingPadCurveActive", CurveModeOptions[4], actual));
                return;
            }

            if (_pendingCustomTarget == target)
            {
                if (now - _pendingCustomTargetAt < CustomConfirmTimeoutMs)
                {
                    SetCurveStatus(AppStrings.FormatText(
                        "CoolingPadCurveConfirming", target, actual));
                    return;
                }

                _pendingCustomTarget = 0;
                _failedCustomTarget = target;
                _customRetryAfter = now + CustomRetryDelayMs;
                ClearDeviceTarget();
                SetCurveStatus(AppStrings.FormatText(
                    "CoolingPadCurveError",
                    $"target {target} RPM was not confirmed (last readback {actual} RPM)"));
                return;
            }

            // A periodic read-only check found that the pad target changed outside
            // this curve. Reapply the curve target on the next tick.
            _lastCurveRpm = null;
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveApplied", CurveModeOptions[4]));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (_disposed || generation != _curveGeneration) return;
            _pendingCustomTarget = 0;
            _failedCustomTarget = target;
            _customRetryAfter = Environment.TickCount64 + CustomRetryDelayMs;
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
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
        _lastCurveRpm = null;
        ResetCustomConfirmationState();
        _curveTimer?.Stop();
        _curveCancellation?.Cancel();
        _curveCancellation?.Dispose();
        _curveCancellation = null;
    }

    private void StopHostCurve()
    {
        ++_curveGeneration;
        _curveActive = false;
        _activeCustomCurve = [];
        _lastCurveRpm = null;
        ResetCustomConfirmationState();
    }

    private void StopCurveAndSelectManual()
    {
        // A pending temperature sample must not start another write while we drain the tick.
        StopHostCurve();
        _selectedCurveModeIndex = 0;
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
