using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

// Keep the fourth byte of 0D:82 intact for diagnostics and zone comparisons.
// FF is an invalid reading. Only 00 and 01 have a defined mode on the wire.
internal readonly record struct BladeFanReading(byte Raw)
{
    internal static bool IsReadable(byte value) => value != 0xFF;

    internal static BladeFanReading Parse(byte value) =>
        IsReadable(value) ? new(value) :
            throw new InvalidOperationException($"Blade returned an unknown fan mode: 0x{value:X2}.");

    internal BladeFanMode? Mode => Raw is 0x00 or 0x01 ? (BladeFanMode)Raw : null;
    internal byte? UnmappedValue => Mode is null ? Raw : null;
    internal BladeFanMode ControlCommandFor(ushort productId) => Mode ??
        (BladeModelCapabilities.CanControlWithUnmappedFanStatus(productId, Raw)
            ? BladeFanMode.Automatic
            : throw new InvalidOperationException(
                $"Blade PID {productId:X4} fan status 0x{Raw:X2} is read-only."));

    // A performance change can leave the same opaque status in place. An
    // explicit fan change still needs an exact readback of the requested mode.
    internal bool MatchesPerformanceWrite(BladeFanReading actual, BladeFanMode command) =>
        actual.Mode == command || (command == BladeFanMode.Automatic && Mode is null && actual == this);

    public override string ToString() => Mode?.ToString() ?? $"0x{Raw:X2}";
}

internal sealed record BladeThermalState(
    BladePerformanceMode PerformanceMode,
    BladeFanReading Fan,
    byte PerformanceModeByte,
    BladeFanMode FanCommand)
{
    internal bool MatchesRestore(BladeThermalState actual) =>
        actual.PerformanceModeByte == PerformanceModeByte && Fan.MatchesPerformanceWrite(actual.Fan, FanCommand);

    internal string RestorationMessage => Fan.Mode is null
        ? "The previous performance mode was restored using the automatic fan command."
        : "The original state was restored.";
}

internal sealed record BladeFanTransactionState(
    BladeThermalState Thermal,
    int CpuTargetRpm,
    int GpuTargetRpm)
{
    internal BladeFanControlSnapshot ToPublic() => new(
        Thermal.PerformanceMode, Thermal.FanCommand, CpuTargetRpm, GpuTargetRpm)
    {
        UnmappedFanMode = Thermal.Fan.UnmappedValue,
    };
}
