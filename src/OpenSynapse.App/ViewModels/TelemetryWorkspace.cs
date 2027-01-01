using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Sensors;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The system telemetry page: the performance sampler, the battery readouts, and the
/// poll that keeps them live. Device telemetry stays with the shell because it drives the
/// Blade and Viper controls.
/// </summary>
public sealed partial class TelemetryWorkspace : INotifyPropertyChanged
{
    private readonly IPerformanceMonitor _performanceMonitor;
    private readonly IPowerSourceProvider _powerSourceProvider;
    private readonly Func<bool> _isDisplayAvailable;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly Action<string> _setPerformanceError;
    private readonly SystemTelemetryViewModel _system = new();
    private readonly SemaphoreSlim _performanceSamplingSignal = new(0, 1);
    private int _performanceSamplingEnabled = 1;
    private int _samplingAvailable = 1;
    private int _samplingRevision;
    private readonly object _samplingGate = new();
    private CancellationTokenSource? _performanceCancellation;

    public TelemetryWorkspace(
        IPerformanceMonitor performanceMonitor,
        IPowerSourceProvider powerSourceProvider,
        Func<bool> isDisplayAvailable,
        Func<PowerSourceKind> currentPowerSource,
        Action<string> setPerformanceError)
    {
        _performanceMonitor = performanceMonitor;
        _powerSourceProvider = powerSourceProvider;
        _isDisplayAvailable = isDisplayAvailable;
        _currentPowerSource = currentPowerSource;
        _setPerformanceError = setPerformanceError;
        _system.PropertyChanged += (_, args) => PropertyChanged?.Invoke(this, args);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event Action<DeviceBatteryReading>? BatteryObserved;

    internal string TelemetryTimeText => _system.TelemetryTimeText;
    public string CpuName => _system.CpuName;
    public string CpuValue => _system.CpuValue;
    public double CpuPercent => _system.CpuPercent;
    public string CpuTemperatureText => _system.CpuTemperatureText;
    public string CpuPowerText => _system.CpuPowerText;
    public string CpuClockText => _system.CpuClockText;
    public string CpuVoltageText => _system.CpuVoltageText;
    public string CpuLimitsText => _system.CpuLimitsText;
    public string CpuLimitDetails => _system.CpuLimitDetails;
    public string CpuSensorText => _system.CpuSensorText;
    internal CpuSensorReadings CpuReadings => _system.CpuReadings;
    public string CpuLiveText => _system.CpuLiveText;
    public bool HasCpuSensors => _system.HasCpuSensors;
    public bool HasCpuLiveMetrics => _system.HasCpuLiveMetrics;
    public bool HasCpuSensorDetails => _system.HasCpuSensorDetails;
    public bool HasCpuLimits => _system.HasCpuLimits;
    public string CpuTemperaturePeakText => _system.CpuTemperaturePeakText;
    public string CpuPowerPeakText => _system.CpuPowerPeakText;
    public string CpuClockPeakText => _system.CpuClockPeakText;
    public string GpuName => _system.GpuName;
    public string GpuValue => _system.GpuValue;
    public double GpuPercent => _system.GpuPercent;
    public string GpuTemperatureText => _system.GpuTemperatureText;
    public string GpuPowerText => _system.GpuPowerText;
    public string GpuClockText => _system.GpuClockText;
    public string GpuTemperaturePeakText => _system.GpuTemperaturePeakText;
    public string GpuPowerPeakText => _system.GpuPowerPeakText;
    public string GpuClockPeakText => _system.GpuClockPeakText;
    public string GpuMemoryLabel => _system.GpuMemoryLabel;
    public string GpuMemoryText => _system.GpuMemoryText;
    public string MemoryValue => _system.MemoryValue;
    public string MemoryDetail => _system.MemoryDetail;
    public string MemoryClockText => _system.MemoryClockText;
    public double MemoryPercent => _system.MemoryPercent;
    public string StorageValue => _system.StorageValue;
    public string StorageDetail => _system.StorageDetail;
    public double StoragePercent => _system.StoragePercent;
    public string BatteryHealthValue => _system.BatteryHealthValue;
    public string BatteryHealthDetail => _system.BatteryHealthDetail;
    public string BatteryChargeValue { get; private set; } = "--";
    internal (double? Cpu, double? Gpu) Temperatures => (_system.CpuTemperatureCelsius, _system.HottestGpuTemperatureCelsius ?? _system.GpuTemperatureCelsius);
    public string BatteryChargeState { get; private set; } = string.Empty;
    internal int? BatteryPercent { get; private set; }
    internal bool? IsCharging { get; private set; }

    internal async Task RefreshPerformanceAsync(CancellationToken cancellationToken, bool scheduled = false)
    {
        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int revision;
        lock (_samplingGate)
        {
            revision = _samplingRevision;
            if (scheduled && !IsPerformanceSamplingActive) return;
            if (scheduled) _performanceCancellation = read;
        }
        bool Accept() => !read.IsCancellationRequested &&
            (!scheduled || revision == Volatile.Read(ref _samplingRevision) && IsPerformanceSamplingActive);
        try
        {
            var snapshot = await Task.Run(
                () => _performanceMonitor.SampleAsync(read.Token).AsTask(), read.Token);
            if (!Accept()) return;
            _system.Apply(snapshot);
            RefreshBatteryCharge();
            _setPerformanceError(snapshot.ErrorMessage ?? string.Empty);
        }
        catch (OperationCanceledException) when (scheduled && read.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            if (Accept()) SetPerformanceUnavailable(exception.Message);
        }
        finally
        {
            lock (_samplingGate)
                if (ReferenceEquals(_performanceCancellation, read)) _performanceCancellation = null;
        }
    }

    internal async Task RefreshBatteryHealthAsync(CancellationToken cancellationToken)
    {
        var snapshot = await Task.Run(WindowsBatteryHealthReader.TryRead, cancellationToken);
        _system.ApplyBatteryHealth(snapshot);
        RefreshBatteryCharge();
    }

    internal void RefreshBatteryCharge()
    {
        var percent = _powerSourceProvider.BatteryPercent;
        var charging = _powerSourceProvider.IsCharging;
        if (BatteryPercent != percent)
        {
            BatteryPercent = percent;
            BatteryChargeValue = percent is { } value ? $"{value}%" : "--";
            OnPropertyChanged(nameof(BatteryPercent));
            OnPropertyChanged(nameof(BatteryChargeValue));
        }
        if (IsCharging != charging)
        {
            IsCharging = charging;
            OnPropertyChanged(nameof(IsCharging));
        }
        var state = percent is null
            ? AppStrings.Text("BatteryChargeUnavailable")
            : charging == true
                ? AppStrings.Text("BatteryChargeCharging")
                : _currentPowerSource() == PowerSourceKind.Battery
                    ? AppStrings.Text("BatteryChargeDischarging")
                    : AppStrings.Text("BatteryChargeIdle");
        if (BatteryChargeState == state) return;
        BatteryChargeState = state;
        OnPropertyChanged(nameof(BatteryChargeState));
    }

    internal void RefreshLocalization() => _system.RefreshLocalization();

    internal void NotifyBatteryObserved(DeviceBatteryReading reading) =>
        BatteryObserved?.Invoke(reading);

    internal void SetPerformanceSamplingEnabled(bool enabled)
    {
        if (Interlocked.Exchange(ref _performanceSamplingEnabled, enabled ? 1 : 0) !=
            (enabled ? 1 : 0))
        {
            NotifySamplingStateChanged();
        }
    }

    // HID idle does not suspend CPU/GPU sampling or the independent temperature consumers.
    internal void SetSamplingAvailable(bool available)
    {
        if (Interlocked.Exchange(ref _samplingAvailable, available ? 1 : 0) != (available ? 1 : 0))
            NotifySamplingStateChanged();
    }

    internal async Task RunPerformanceLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                while (!IsPerformanceSamplingActive)
                {
                    await _performanceSamplingSignal.WaitAsync(cancellationToken);
                }

                _performanceSamplingSignal.Wait(0);
                await RefreshPerformanceAsync(cancellationToken, scheduled: true);
                await _performanceSamplingSignal.WaitAsync(
                    TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    internal void NotifySamplingStateChanged()
    {
        lock (_samplingGate)
        {
            Interlocked.Increment(ref _samplingRevision);
            _performanceCancellation?.Cancel();
        }
        try
        {
            _performanceSamplingSignal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private bool IsPerformanceSamplingActive =>
        Volatile.Read(ref _performanceSamplingEnabled) != 0 &&
        Volatile.Read(ref _samplingAvailable) != 0 &&
        _isDisplayAvailable();

    internal bool IsSamplingEnabled => Volatile.Read(ref _performanceSamplingEnabled) != 0;

    private void SetPerformanceUnavailable(string error)
    {
        _system.MarkUnavailable();
        _setPerformanceError(AppStrings.FormatText("PerformanceSamplingError", error));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
