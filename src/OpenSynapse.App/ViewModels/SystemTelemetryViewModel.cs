using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App.ViewModels;

internal readonly record struct CpuSensorReadings(string? Voltage, string? Hottest, string? Performance, string? Efficient, string? Ppt);

public sealed class SystemTelemetryViewModel : INotifyPropertyChanged
{
    private string _telemetryTimeText = AppStrings.Text("Text_E63FBFB1");
    private string _cpuName = "CPU";
    private string _cpuValue = "--";
    private double _cpuPercent;
    private double? _cpuTemperatureCelsius;
    private string _cpuTemperatureText = "--";
    private string _cpuPowerText = "--";
    private string _cpuClockText = "--";
    private CpuSensorData? _sensors;
    private bool _hasCpuSensors;
    private bool _hasCpuLiveMetrics;
    private bool _hasCpuLimits;
    private string _cpuVoltageText = "--";
    private string _cpuLimitsText = "--";
    private string _cpuLimitDetails = "--";
    private string _cpuSensorText = string.Empty;
    private string _cpuLiveText = string.Empty;
    private readonly TelemetryPeakTracker _peaks = new();
    private string _cpuTemperaturePeakText = "--";
    private string _cpuPowerPeakText = "--";
    private string _cpuClockPeakText = "--";
    private string _gpuName = "GPU";
    private string _gpuValue = "--";
    private double _gpuPercent;
    private double? _gpuTemperatureCelsius;
    private double? _hottestGpuTemperatureCelsius;
    private string _gpuTemperatureText = "--";
    private string _gpuPowerText = "--";
    private string _gpuClockText = "--";
    private string _gpuTemperaturePeakText = "--";
    private string _gpuPowerPeakText = "--";
    private string _gpuClockPeakText = "--";
    private string _gpuMemoryText = "--";
    private string _gpuMemoryUsedText = "--";
    private double _gpuMemoryPercent;
    private bool _hasGpuUsage;
    private bool _hasGpuMemory;
    private bool _hasCpuUsage;
    private string _memoryValue = "--";
    private string _memoryUsedText = "--";
    private bool _hasMemory;
    private string _memoryDetail = "-- / -- GB";
    private string _memoryClockText = "--";
    private double _memoryPercent;
    private string _storageValue = "--";
    private string _storageDetail = "-- / -- GB";
    private double _storagePercent;
    private string _batteryHealthValue = "--";
    private string _batteryHealthDetail = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string TelemetryTimeText { get => _telemetryTimeText; private set => SetField(ref _telemetryTimeText, value); }
    public string CpuName { get => _cpuName; private set => SetField(ref _cpuName, value); }
    public string CpuValue { get => _cpuValue; private set => SetField(ref _cpuValue, value); }
    public double CpuPercent { get => _cpuPercent; private set => SetField(ref _cpuPercent, value); }
    public bool HasCpuUsage { get => _hasCpuUsage; private set => SetField(ref _hasCpuUsage, value); }
    internal double? CpuTemperatureCelsius { get => _cpuTemperatureCelsius; private set => SetField(ref _cpuTemperatureCelsius, value); }
    public string CpuTemperatureText { get => _cpuTemperatureText; private set => SetField(ref _cpuTemperatureText, value); }
    public string CpuPowerText { get => _cpuPowerText; private set => SetField(ref _cpuPowerText, value); }
    public string CpuClockText { get => _cpuClockText; private set => SetField(ref _cpuClockText, value); }
    public bool HasCpuSensors => _hasCpuSensors;
    public bool HasCpuSensorDetails => CpuSensorText.Length != 0;
    public bool HasCpuLimits => _hasCpuLimits;
    public string CpuVoltageText => _cpuVoltageText;
    public string CpuLimitsText => _cpuLimitsText;
    public string CpuLimitDetails => _cpuLimitDetails;
    public string CpuSensorText => _cpuSensorText;
    internal CpuSensorReadings CpuReadings { get; private set; }
    public string CpuLiveText => _cpuLiveText;
    public bool HasCpuLiveMetrics => _hasCpuLiveMetrics;
    public string CpuTemperaturePeakText { get => _cpuTemperaturePeakText; private set => SetField(ref _cpuTemperaturePeakText, value); }
    public string CpuPowerPeakText { get => _cpuPowerPeakText; private set => SetField(ref _cpuPowerPeakText, value); }
    public string CpuClockPeakText { get => _cpuClockPeakText; private set => SetField(ref _cpuClockPeakText, value); }
    public string GpuName { get => _gpuName; private set => SetField(ref _gpuName, value); }
    public string GpuValue { get => _gpuValue; private set => SetField(ref _gpuValue, value); }
    public double GpuPercent { get => _gpuPercent; private set => SetField(ref _gpuPercent, value); }
    public bool HasGpuUsage { get => _hasGpuUsage; private set => SetField(ref _hasGpuUsage, value); }
    internal double? GpuTemperatureCelsius { get => _gpuTemperatureCelsius; private set => SetField(ref _gpuTemperatureCelsius, value); }
    internal double? HottestGpuTemperatureCelsius { get => _hottestGpuTemperatureCelsius; private set => SetField(ref _hottestGpuTemperatureCelsius, value); }
    public string GpuTemperatureText { get => _gpuTemperatureText; private set => SetField(ref _gpuTemperatureText, value); }
    public string GpuPowerText { get => _gpuPowerText; private set => SetField(ref _gpuPowerText, value); }
    public string GpuClockText { get => _gpuClockText; private set => SetField(ref _gpuClockText, value); }
    public string GpuTemperaturePeakText { get => _gpuTemperaturePeakText; private set => SetField(ref _gpuTemperaturePeakText, value); }
    public string GpuPowerPeakText { get => _gpuPowerPeakText; private set => SetField(ref _gpuPowerPeakText, value); }
    public string GpuClockPeakText { get => _gpuClockPeakText; private set => SetField(ref _gpuClockPeakText, value); }
    public string GpuMemoryLabel => AppStrings.Text("GpuMemoryLabel");
    public string GpuMemoryText { get => _gpuMemoryText; private set => SetField(ref _gpuMemoryText, value); }
    public string GpuMemoryUsedText { get => _gpuMemoryUsedText; private set => SetField(ref _gpuMemoryUsedText, value); }
    public double GpuMemoryPercent { get => _gpuMemoryPercent; private set => SetField(ref _gpuMemoryPercent, value); }
    public bool HasGpuMemory { get => _hasGpuMemory; private set => SetField(ref _hasGpuMemory, value); }
    public string MemoryValue { get => _memoryValue; private set => SetField(ref _memoryValue, value); }
    public string MemoryUsedText { get => _memoryUsedText; private set => SetField(ref _memoryUsedText, value); }
    public bool HasMemory { get => _hasMemory; private set => SetField(ref _hasMemory, value); }
    public string MemoryDetail { get => _memoryDetail; private set => SetField(ref _memoryDetail, value); }
    public string MemoryClockText { get => _memoryClockText; private set => SetField(ref _memoryClockText, value); }
    public double MemoryPercent { get => _memoryPercent; private set => SetField(ref _memoryPercent, value); }
    public string StorageValue { get => _storageValue; private set => SetField(ref _storageValue, value); }
    public string StorageDetail { get => _storageDetail; private set => SetField(ref _storageDetail, value); }
    public double StoragePercent { get => _storagePercent; private set => SetField(ref _storagePercent, value); }
    public string BatteryHealthValue { get => _batteryHealthValue; private set => SetField(ref _batteryHealthValue, value); }
    public string BatteryHealthDetail { get => _batteryHealthDetail; private set => SetField(ref _batteryHealthDetail, value); }

    public void Apply(PerformanceSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.CpuName)) CpuName = snapshot.CpuName;
        CpuValue = FormatPercent(snapshot.CpuUsagePercent);
        CpuPercent = snapshot.CpuUsagePercent ?? 0;
        HasCpuUsage = snapshot.CpuUsagePercent is not null;
        CpuTemperatureCelsius = snapshot.CpuTemperatureCelsius;
        CpuTemperatureText = FormatNumber(snapshot.CpuTemperatureCelsius, "0", "°C");
        CpuPowerText = FormatNumber(snapshot.CpuPowerWatts, "0.0", " W");
        CpuClockText = FormatNumber(snapshot.CpuClockMegahertz, "0", " MHz");
        UpdateCpuSensors(snapshot.CpuSensors);

        if (!string.IsNullOrWhiteSpace(snapshot.GpuName) &&
            !StringComparer.Ordinal.Equals(GpuName, snapshot.GpuName))
        {
            GpuName = snapshot.GpuName;
            GpuTemperatureText = "--";
            GpuPowerText = "--";
            GpuClockText = "--";
            GpuMemoryText = "--";
            GpuMemoryUsedText = "--";
        }

        _peaks.Apply(snapshot);
        CpuTemperaturePeakText = FormatRange(
            _peaks.CpuTemperatureLowCelsius,
            _peaks.CpuTemperaturePeakCelsius,
            "0",
            "°C") + (snapshot.CpuTemperatureSource is { } source ? $" · {source}" : "");
        CpuPowerPeakText = FormatRange(_peaks.CpuPowerLowWatts, _peaks.CpuPowerPeakWatts, "0.0", " W");
        CpuClockPeakText = FormatRange(_peaks.CpuClockLowMegahertz, _peaks.CpuClockPeakMegahertz, "0", " MHz");

        GpuValue = FormatPercent(snapshot.GpuUsagePercent);
        GpuPercent = snapshot.GpuUsagePercent ?? 0;
        HasGpuUsage = snapshot.GpuUsagePercent is not null;
        GpuTemperatureCelsius = snapshot.GpuTemperatureCelsius;
        HottestGpuTemperatureCelsius = snapshot.HottestGpuTemperatureCelsius;
        GpuTemperatureText = FormatNumber(snapshot.GpuTemperatureCelsius, "0", "°C");
        GpuPowerText = FormatNumber(snapshot.GpuPowerWatts, "0.0", " W");
        GpuClockText = FormatNumber(snapshot.GpuClockMegahertz, "0", " MHz");
        GpuTemperaturePeakText = FormatRange(
            _peaks.GpuTemperatureLowCelsius,
            _peaks.GpuTemperaturePeakCelsius,
            "0",
            "°C");
        GpuPowerPeakText = FormatRange(_peaks.GpuPowerLowWatts, _peaks.GpuPowerPeakWatts, "0.0", " W");
        GpuClockPeakText = FormatRange(_peaks.GpuClockLowMegahertz, _peaks.GpuClockPeakMegahertz, "0", " MHz");
        GpuMemoryText = snapshot.GpuMemoryUsedMebibytes is long used &&
                        snapshot.GpuMemoryTotalMebibytes is long total
            ? $"{used:N0} / {total:N0} MiB"
            : "--";
        var gpuMemoryPercent = CalculatePercent(
            snapshot.GpuMemoryUsedMebibytes,
            snapshot.GpuMemoryTotalMebibytes);
        GpuMemoryPercent = gpuMemoryPercent ?? 0;
        HasGpuMemory = gpuMemoryPercent is not null;
        GpuMemoryUsedText = FormatMebibytes(snapshot.GpuMemoryUsedMebibytes);

        MemoryUsedText = FormatGigabytes(snapshot.MemoryUsedBytes);
        if (CalculatePercent(snapshot.MemoryUsedBytes, snapshot.MemoryTotalBytes) is double memoryPercent)
        {
            MemoryPercent = memoryPercent;
            MemoryValue = FormatPercent(memoryPercent);
            MemoryDetail = FormatBytePair(snapshot.MemoryUsedBytes, snapshot.MemoryTotalBytes);
            HasMemory = true;
        }
        else
        {
            MemoryPercent = 0;
            MemoryValue = "--";
            MemoryDetail = "-- / -- GB";
            HasMemory = false;
        }

        MemoryClockText = FormatNumber(snapshot.MemoryClockMegahertz, "0", " MHz");

        if (CalculatePercent(snapshot.StorageUsedBytes, snapshot.StorageTotalBytes) is double storagePercent)
        {
            StoragePercent = storagePercent;
            StorageValue = FormatPercent(storagePercent);
            StorageDetail = FormatBytePair(snapshot.StorageUsedBytes, snapshot.StorageTotalBytes);
        }
        else
        {
            StoragePercent = 0;
            StorageValue = "--";
            StorageDetail = "-- / -- GB";
        }

        TelemetryTimeText = AppStrings.FormatText("LiveSampleTime", snapshot.CapturedAt.ToLocalTime());
    }

    public void ApplyBatteryHealth(BatteryHealthSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            BatteryHealthValue = "--";
            BatteryHealthDetail = AppStrings.Text("BatteryHealthUnavailable");
            return;
        }

        BatteryHealthValue = snapshot.HealthPercent is double percent
            ? $"{percent:0.0}%"
            : "--";
        BatteryHealthDetail = AppStrings.FormatText(
            "BatteryHealthDetail",
            snapshot.DesignCapacityMilliwattHours / 1000.0,
            snapshot.FullChargeCapacityMilliwattHours / 1000.0,
            snapshot.CycleCount);
    }

    public void MarkUnavailable()
    {
        UpdateCpuSensors(null);
        TelemetryTimeText = AppStrings.Text("PerformanceSamplingUnavailable");
    }

    private void UpdateCpuSensors(CpuSensorData? sensors)
    {
        // A provider can reuse its mutable sample. Compare the displayed values, not the reference.
        if (sensors is not null || _sensors is not null)
        {
            _sensors = sensors;
            SetField(ref _cpuVoltageText, FormatNumber(sensors?.MaxCoreVolts, "0.000", " V"), nameof(CpuVoltageText));
            var hadDetails = HasCpuSensorDetails;
            CpuReadings = new(
                sensors?.MaxCoreVolts is null ? null : CpuVoltageText,
                sensors?.HottestCoreCelsius is { } hottest ? $"{hottest:0}°C" : null,
                sensors?.PerformanceClockMhz is { } performance ? $"{performance / 1000d:0.00} GHz" : null,
                sensors?.EfficientClockMhz is { } efficient ? $"{efficient / 1000d:0.00} GHz" : null,
                sensors?.FastPptWatts is { } watts ? $"{watts:0.0} W" : null);
            SetField(ref _cpuSensorText, JoinReadings(
                CpuReadings.Performance is { } p ? $"P {p}" : null,
                CpuReadings.Efficient is { } e ? $"E {e}" : null,
                CpuReadings.Ppt is { } ppt ? $"PPT {ppt}" : null,
                CpuReadings.Voltage is { } voltage ? $"{AppStrings.Text("PerformanceOverlayMetricCpuVoltage")} {voltage}" : null,
                sensors?.HottestCoreCelsius is { } hot ? AppStrings.FormatText("CpuHottestCore", hot) : null), nameof(CpuSensorText));
            if (hadDetails != HasCpuSensorDetails) PropertyChanged?.Invoke(this, new(nameof(HasCpuSensorDetails)));
            var limited = sensors is { ThermalLimit: true } or { PowerLimit: true } or { CurrentLimit: true };
            SetField(ref _cpuLimitsText, limited ? LimitNames(true) :
                sensors is { ThermalLimit: false, PowerLimit: false, CurrentLimit: false } ? AppStrings.Text("CpuLimitNone") : "--",
                nameof(CpuLimitsText));
            SetField(ref _cpuLimitDetails, limited ? AppStrings.FormatText("CpuLimitActive", LimitNames(false)) : CpuLimitsText,
                nameof(CpuLimitDetails));
            SetField(ref _hasCpuLimits, limited, nameof(HasCpuLimits));
            SetField(ref _hasCpuSensors, sensors?.HasReadings() == true, nameof(HasCpuSensors));
        }
        SetField(ref _cpuLiveText, JoinReadings(
            CpuTemperatureText == "--" ? null : CpuTemperatureText,
            CpuPowerText == "--" ? null : CpuPowerText,
            CpuClockText == "--" ? null : CpuClockText, CpuSensorText), nameof(CpuLiveText));
        SetField(ref _hasCpuLiveMetrics, _cpuLiveText.Length != 0, nameof(HasCpuLiveMetrics));
    }

    private string LimitNames(bool compact) => JoinReadings(
        _sensors?.ThermalLimit == true ? compact ? "T" : AppStrings.Text("CpuLimitThermal") : null,
        _sensors?.PowerLimit == true ? compact ? "P" : AppStrings.Text("CpuLimitPower") : null,
        _sensors?.CurrentLimit == true ? compact ? "EDP" : AppStrings.Text("CpuLimitCurrent") : null);

    private static string JoinReadings(params string?[] values) =>
        string.Join(" · ", values.Where(value => !string.IsNullOrEmpty(value)));

    public void RefreshLocalization()
    {
        UpdateCpuSensors(_sensors);
        PropertyChanged?.Invoke(this, new(string.Empty));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
        return true;
    }

    private static string FormatRange<T>(T? low, T? peak, string format, string suffix)
        where T : struct, IFormattable =>
        low is null || peak is null
            ? "--"
            : AppStrings.FormatText(
                "TelemetryPeakRange",
                low.Value.ToString(format, null) + suffix,
                peak.Value.ToString(format, null) + suffix);

    private static double? CalculatePercent<T>(T? used, T? total) where T : struct, IConvertible
    {
        if (used is null || total is null) return null;
        var totalValue = total.Value.ToDouble(null);
        return totalValue <= 0 ? null : Math.Clamp(used.Value.ToDouble(null) * 100 / totalValue, 0, 100);
    }

    private static string FormatPercent(double? value) => value is null ? "--" : $"{value:0}%";

    private static string FormatMebibytes(long? value) =>
        value is null ? "--" : $"{value.Value / 1024.0:0.0} GB";

    private static string FormatGigabytes(ulong? value) =>
        value is null ? "--" : $"{value.Value / 1024.0 / 1024 / 1024:0.0} GB";

    private static string FormatNumber<T>(T? value, string format, string suffix) where T : struct, IFormattable =>
        value is null ? "--" : value.Value.ToString(format, null) + suffix;

    private static string FormatBytePair<T>(T? used, T? total) where T : struct, IConvertible
    {
        if (used is null || total is null) return "-- / -- GB";
        var usedGibibytes = used.Value.ToDouble(null) / 1024 / 1024 / 1024;
        var totalGibibytes = total.Value.ToDouble(null) / 1024 / 1024 / 1024;
        return totalGibibytes >= 1024
            ? $"{usedGibibytes / 1024:0.00} / {totalGibibytes / 1024:0.00} TB"
            : $"{usedGibibytes:0.0} / {totalGibibytes:0.0} GB";
    }
}
