using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

public static class BladeBoostProtocol
{
    /// <summary>
    /// rzDevice25 getAdvFanMode()/setAdvFanMode() default to profile 1; every Boost
    /// read and write asks the firmware for that same profile.
    /// </summary>
    public static readonly byte ProfileId = BladeThermalWire.Profile;

    public const byte CpuCluster = 0x01;
    public const byte GpuCluster = 0x02;

    public static byte[] CreateGetArguments(byte cluster) => CreateSetArguments(cluster, 0);

    public static byte[] CreateSetArguments(byte cluster, byte value)
    {
        var payload = new byte[BladeThermalWire.SetAdvancedMode.Size];
        BladeThermalWire.WriteSelector(payload, ProfileId, cluster, value);
        return payload;
    }

    public static BladeCpuBoostMode ParseCpu(ReadOnlySpan<byte> response, byte profileId) =>
        ParseValue(response, profileId, CpuCluster, "CPU") switch
        {
            0x00 => BladeCpuBoostMode.Low,
            0x01 => BladeCpuBoostMode.Medium,
            0x02 => BladeCpuBoostMode.High,
            0x03 => BladeCpuBoostMode.Boost,
            0x04 => BladeCpuBoostMode.Undervolt,
            var value => throw new InvalidOperationException($"Blade returned an unknown CPU Boost value: 0x{value:X2}."),
        };

    public static BladeGpuBoostMode ParseGpu(ReadOnlySpan<byte> response, byte profileId) =>
        ParseValue(response, profileId, GpuCluster, "GPU") switch
        {
            0x00 => BladeGpuBoostMode.Low,
            0x01 => BladeGpuBoostMode.Medium,
            0x02 => BladeGpuBoostMode.High,
            // THERMAL_FAN_ADVANCE_MODE_WATTAGE.Extreme in the Synapse middleware.
            0x03 => BladeGpuBoostMode.Extreme,
            var value => throw new InvalidOperationException($"Blade returned an unknown GPU Boost value: 0x{value:X2}."),
        };

    private static byte ParseValue(ReadOnlySpan<byte> response, byte profileId, byte expectedCluster, string name)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidOperationException($"Blade {name} Boost response length is not {RazerFeatureReport.Length} bytes.");
        }
        if (response[6] < 3)
        {
            throw new InvalidOperationException($"Blade {name} Boost response is too short: {response[6]} < 3.");
        }

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        // Blade firmware echoes the profile it was given. 029F can answer profile 0
        // even when the shared request carries profile 1; the transport already
        // matched the command, so accept either profile and reject anything else.
        if ((arguments[BladeThermalWire.ObjectOffset] != BladeThermalWire.OmittedProfile && arguments[BladeThermalWire.ObjectOffset] != profileId) ||
            arguments[BladeThermalWire.FanOffset] != expectedCluster)
        {
            throw new InvalidOperationException(
                $"Blade returned an incorrect {name} Boost group: {arguments[BladeThermalWire.ObjectOffset]:X2}/{arguments[BladeThermalWire.FanOffset]:X2}.");
        }

        return arguments[BladeThermalWire.ValueOffset];
    }
}
