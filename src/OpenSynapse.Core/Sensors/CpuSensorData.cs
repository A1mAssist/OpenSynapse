namespace OpenSynapse.Core.Sensors;

// Also serialized by the .NET Framework XTU host. Null means not reported, never zero.
public sealed class CpuSensorData
{
    public double? PackageCelsius { get; set; }
    public double? PackageWatts { get; set; }
    public double? FastPptWatts { get; set; }
    public int? MaxClockMhz { get; set; }
    public int? PerformanceClockMhz { get; set; }
    public int? EfficientClockMhz { get; set; }
    public double? MaxCoreVolts { get; set; }
    public double? HottestCoreCelsius { get; set; }
    public bool? ThermalLimit { get; set; }
    public bool? PowerLimit { get; set; }
    public bool? CurrentLimit { get; set; }

    public bool HasReadings() => PackageCelsius.HasValue || PackageWatts.HasValue || FastPptWatts.HasValue || MaxClockMhz.HasValue ||
        MaxCoreVolts.HasValue || HottestCoreCelsius.HasValue || ThermalLimit.HasValue || PowerLimit.HasValue ||
        CurrentLimit.HasValue;
}
