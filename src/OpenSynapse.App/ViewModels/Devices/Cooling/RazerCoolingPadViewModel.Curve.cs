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
    private const int CurveConfirmTimeoutMs = 8000;
    private const int CurveRetryDelayMs = 10000;
    private const int CurveRecheckIntervalMs = 15000;
    private int _pendingCurveTarget;
    private long _pendingCurveTargetAt;
    private long _lastCurveConfirmedAt;
    private int _failedCurveTarget;
    private long _curveRetryAfter;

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
            if (value is >= 0 and <= 4 && SetField(ref _selectedCurveModeIndex, value))
            {
                OnPropertyChanged(nameof(SelectedSmartCurveIndex));
                OnPropertyChanged(nameof(CanApplyCurve));
                OnPropertyChanged(nameof(CustomCurveVisibility));
                if (SelectedFanControlIndex == 1) ScheduleFanAutoApply();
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
            if (value is >= 0 and <= 2 && SetField(ref _selectedCurveSourceIndex, value) && SelectedFanControlIndex == 1)
                ScheduleFanAutoApply();
        }
    }

    public string CurveStatusText => _curveStatusText;

    public bool CanApplyCurve => CanApply && _performanceMonitor is not null;

    /// <summary>
    /// NumberBox spin buttons must stay enabled while an auto-apply is saving.
    /// Disabling the owning ItemsControl under the pointer and re-enabling it on
    /// completion can leave its RepeatButton repeating clicks on hover, editing
    /// the value again and starting another save indefinitely.
    /// </summary>
    public bool CanEditCurvePoints => IsConnected && _isPadPoweredOn && !_disposed && !FanLocked && _performanceMonitor is not null;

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

        if (_service is null)
        {
            SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
            return;
        }

        CancelFanAutoApply();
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
            if (selectedIndex == 0)
            {
                await _curveTask;
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || !IsConnected || FanLocked) return;
                StopCurveAndSelectManual();
                return;
            }
            // Custom curves are driven entirely by this app. They must not depend on
            // the firmware accepting a Balanced preset before the first target write.
            if (selectedIndex == 4)
            {
                if (!await ApplyFanEditAsync(null, profile =>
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
                if (_disposed || !IsConnected || FanLocked) return;
                SetError(string.Empty);
                ActivateCustomCurve(customPoints!, source);
            }
            else
            {
                if (!await ApplyFanEditAsync(
                    (service, previous) => service.SetSmartModeAsync((RazerCoolingPadSmartMode)(selectedIndex + 2), previous, cancellationToken),
                    profile =>
                    {
                        profile.FanMode = ((RazerCoolingPadCurveMode)(selectedIndex - 1)).ToString();
                        profile.FanTargetRpm = null;
                        profile.FanCurve = CreateCurveProfile((int)source);
                    }, cancellationToken)) return;
                ClearDeviceTarget();
                SetError(string.Empty);
                ActivateSmartCurve(selectedIndex, source);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (FanLocked) return;
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
            return;
        }

        finally { IsBusy = false; }

        if (_disposed || !IsConnected || FanLocked || cancellationToken.IsCancellationRequested) return;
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

    private void ActivateSmartCurve(int index, RazerCoolingPadTemperatureSource source)
    {
        StopHostCurve();
        _activeCurveMode = (RazerCoolingPadCurveMode)(index - 1);
        _activeCurveSource = source;
        _curveActive = true;
        SelectedFanControlIndex = 1;
    }

    private void ActivateCustomCurve(
        List<RazerCoolingPadCurve.Point> points,
        RazerCoolingPadTemperatureSource source)
    {
        StopHostCurve();
        _activeCurveMode = RazerCoolingPadCurveMode.Balanced;
        _activeCurveSource = source;
        _activeCustomCurve = points;
        _curveActive = true;
        SelectedFanControlIndex = 1;
        ClearDeviceTarget();
        _curveCancellation ??= new CancellationTokenSource();
        EnsureCurveTimer();
        _curveTimer!.Start();
        SetCurveStatus(AppStrings.FormatText("CoolingPadCurveApplied", CurveModeOptions[4]));
    }

    private void ResetCurveConfirmation()
    {
        _pendingCurveTarget = 0;
        _pendingCurveTargetAt = 0;
        _lastCurveConfirmedAt = 0;
        _failedCurveTarget = 0;
        _curveRetryAfter = 0;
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
        SyncFanOwnership();
        var customCurve = _activeCustomCurve.Count > 0;
        if (_disposed || IsBusy || !_isPadPoweredOn || _service is null ||
            _curveCancellation is null || _curveCancellation.IsCancellationRequested ||
            _curveTimer is not { IsEnabled: true })
        {
            return;
        }

        _curveTickRunning = true;
        var generation = _curveGeneration;
        var smartWrite = 0;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _curveCancellation.Token);
        cancellationToken = linked.Token;
        try
        {
            // Check only the hook's existing reader. Never enumerate HID devices
            // or poll DeviceMode on the fan timer while its lifetime is unchanged.
            if (!_buttonsPaused && ButtonReaderCompletion is not null)
                await SyncButtonsAsync(refresh: false, cancellationToken);
            if (_disposed || IsBusy || generation != _curveGeneration ||
                !IsReady && !customCurve && !_service.HyperBoostActive) return;
            if (_hyperBoostActive)
            {
                await RunHyperBoostTickAsync(generation, cancellationToken);
                return;
            }
            if (_service.HyperBoostActive)
            {
                await ExitHyperBoostTakeoverAsync(cancellationToken);
                return;
            }
            if (_fanProfileName is not null && !StringComparer.OrdinalIgnoreCase.Equals(
                    _fanProfileName, _getProfile?.Invoke()?.ActiveProfileName)) return;
            if (!customCurve) await PollPhysicalButtonAsync(cancellationToken);
            if (!_curveActive || _performanceMonitor is null || IsBusy || FanLocked ||
                generation != _curveGeneration) return;

            var source = _activeCurveSource;
            var context = _saveProfile is null ? null : EditContext;
            var (cpu, gpu) = await _performanceMonitor.SampleTemperaturesAsync(
                includeCpu: source != RazerCoolingPadTemperatureSource.Gpu,
                includeGpu: source != RazerCoolingPadTemperatureSource.Cpu,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || IsBusy || FanLocked || generation != _curveGeneration || !IsConnected ||
                context is not null && !Equals(context, EditContext)) return;
            var target = customCurve ? CustomTargetRpm(source, cpu, gpu)
                : RazerCoolingPadCurve.TargetRpm(_activeCurveMode, source, cpu, gpu);
            if (target is not { } rpm)
            {
                SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
                return;
            }

            var targetRpm = RazerCoolingPadProtocol.QuantizeTargetRpm(rpm);
            if (customCurve)
            {
                await ExchangeHostTargetAsync(targetRpm, generation, cancellationToken, hyperBoost: false);
                return;
            }
            if (_lastCurveRpm == targetRpm ||
                (_failedCurveTarget == targetRpm && Environment.TickCount64 < _curveRetryAfter))
            {
                return;
            }

            smartWrite = targetRpm;
            var confirmed = await _service.SetCurveSpeedAsync(targetRpm, cancellationToken);
            if (_disposed || generation != _curveGeneration) return;
            smartWrite = _failedCurveTarget = 0;
            ConfirmSmartTarget(confirmed);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // A background sampler must never take the app down.
            if (_disposed || generation != _curveGeneration) return;
            if (smartWrite != 0)
            {
                _failedCurveTarget = smartWrite;
                _curveRetryAfter = Environment.TickCount64 + CurveRetryDelayMs;
            }
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
        }
        finally
        {
            _curveTickRunning = false;
        }
    }

    private void ConfirmSmartTarget(int confirmed)
    {
        ResetButtonCycle();
        _lastCurveRpm = confirmed;
        _lastCurveConfirmedAt = Environment.TickCount64;
        SetError(string.Empty);
        UpdateDeviceTarget(confirmed);
        SetCurveStatus(AppStrings.FormatText("CoolingPadCurveActive", CurveModeOptions[(int)_activeCurveMode + 1], confirmed));
    }

    private async Task ExchangeHostTargetAsync(int target, int generation, CancellationToken token, bool hyperBoost)
    {
        var now = Environment.TickCount64;
        if (_failedCurveTarget == target && now < _curveRetryAfter) return;
        _failedCurveTarget = 0;
        var name = hyperBoost ? "HyperBoost" : CurveModeOptions[4];
        if (_lastCurveRpm == target && now - _lastCurveConfirmedAt < CurveRecheckIntervalMs)
        {
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveActive", name, target));
            return;
        }

        // A ramping pad may report the previous step. A new step supersedes it immediately.
        var write = _pendingCurveTarget != target && _lastCurveRpm != target;
        if (write)
        {
            _pendingCurveTarget = target;
            _pendingCurveTargetAt = now;
            ClearDeviceTarget();
        }
        try
        {
            var actual = await _service!.ExchangeCurveTargetAsync(target, write, token, hyperBoost);
            token.ThrowIfCancellationRequested();
            if (_disposed || generation != _curveGeneration || !IsConnected) return;
            now = Environment.TickCount64;
            if (actual == target)
            {
                _pendingCurveTarget = 0;
                _lastCurveRpm = target;
                _lastCurveConfirmedAt = now;
                SetError(string.Empty);
                SetReady(true);
                UpdateDeviceTarget(actual);
                SetCurveStatus(AppStrings.FormatText("CoolingPadCurveActive", name, actual));
            }
            else if (_pendingCurveTarget == 0)
            {
                // A periodic read found an external change. Reapply on the next tick.
                ClearDeviceTarget();
                SetCurveStatus(AppStrings.FormatText("CoolingPadCurveApplied", name));
            }
            else if (now - _pendingCurveTargetAt < CurveConfirmTimeoutMs)
            {
                SetCurveStatus(AppStrings.FormatText("CoolingPadCurveConfirming", target, actual));
            }
            else
            {
                throw new TimeoutException($"target {target} RPM was not confirmed (last readback {actual} RPM)");
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (_disposed || generation != _curveGeneration) return;
            _pendingCurveTarget = 0;
            _failedCurveTarget = target;
            _curveRetryAfter = Environment.TickCount64 + CurveRetryDelayMs;
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", exception.Message));
        }
    }

    private void StopCurveTimer()
    {
        StopHostCurve();
        _curveTimer?.Stop();
        _curveCancellation?.Cancel();
        _curveCancellation?.Dispose();
        _curveCancellation = null;
    }

    private void StopHostCurve()
    {
        ++_curveGeneration;
        _curveActive = false;
        ResetButtonCycle();
        _activeCustomCurve = [];
        _lastCurveRpm = null;
        ResetCurveConfirmation();
    }

    private void StopCurveAndSelectManual()
    {
        // A pending temperature sample must not start another write while we drain the tick.
        StopHostCurve();
        SelectedCurveModeIndex = 0;
        SelectedFanControlIndex = 0;
        SetCurveStatus(AppStrings.Text("CoolingPadCurveManualStatus"));
    }

    private void SetCurveStatus(string text)
    {
        SetField(ref _curveStatusText, text, nameof(CurveStatusText));
    }
}
