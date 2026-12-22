using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.XtuHelper;

internal sealed class XtuSensorDecoder(IReadOnlyDictionary<uint, string> units,
    uint[] pClocks, uint[] eClocks, uint[] voltages, uint[] temperatures)
{
    private (double Joules, long Time)? _previous;

    internal CpuSensorData Decode(IReadOnlyDictionary<uint, decimal> values, long? timestamp = null)
    {
        double? Read(uint id, string unit) => units.TryGetValue(id, out var actual) &&
            string.Equals(actual.Trim(), unit, StringComparison.OrdinalIgnoreCase) &&
            values.TryGetValue(id, out var value) ? (double)value : null;
        double? Temperature(uint id) => (Read(id, "°C") ?? Read(id, "C")) is >= 1 and <= 125 and var t ? t : null;
        double? Voltage(uint id) => (Read(id, "V") ?? Read(id, "mV") / 1000) is >= .1 and <= 2 and var v ? v : null;
        int? Clock(uint id) => (Read(id, "MHz") ?? Read(id, "GHz") * 1000) is >= 1 and <= 10000 and var mhz
            ? (int)Math.Round(mhz) : null;
        bool? Limit(uint id) => (Read(id, "") ?? Read(id, "%")) switch
        {
            0 => false, > 0 and <= 100 => true, _ => null,
        };

        var p = Clock(1010) ?? pClocks.Max(Clock);
        var e = Clock(1011) ?? eClocks.Max(Clock);
        // Despite its PackageEnergy name, monitor 1000 normally reports watts already.
        var power = Read(1000, "W");
        if (Read(1000, "J") is >= 0 and var joules)
        {
            var now = timestamp ?? Stopwatch.GetTimestamp();
            if (_previous is { } last && joules > last.Joules && now > last.Time)
            {
                var seconds = (now - last.Time) / (double)Stopwatch.Frequency;
                if (seconds is >= .5 and <= 5) power = (joules - last.Joules) / seconds;
            }
            _previous = (joules, now);
        }
        else _previous = null;

        return new CpuSensorData
        {
            PackageCelsius = Temperature(0xA1000001),
            PackageWatts = power is >= .1 and <= 500 ? power : null,
            PerformanceClockMhz = p, EfficientClockMhz = e,
            MaxClockMhz = p > e ? p : e ?? p,
            MaxCoreVolts = voltages.Max(Voltage),
            HottestCoreCelsius = temperatures.Max(Temperature),
            ThermalLimit = Limit(3), PowerLimit = Limit(22), CurrentLimit = Limit(23),
        };
    }
}
