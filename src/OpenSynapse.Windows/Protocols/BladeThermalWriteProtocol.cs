using System.Buffers.Binary;
using static OpenSynapse.Windows.Protocols.BladeThermalWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// rzDevice25 0D write frames. The table payload is the middleware sequence
/// [class, fan, curve, (temperature, targetHi, targetLo)*, 0xFF].
/// </summary>
public static class BladeThermalWriteProtocol
{
    public static readonly byte CommandClass = SetTable.Class;
    public static readonly byte SetFanModeCommandId = SetMode.Id;
    public static readonly byte SetFanTableCommandId = SetTable.Id;
    public static readonly byte SetAdvanceFanModeCommandId = SetAdvancedMode.Id;
    public static readonly byte SetFanDutyCycleCommandId = SetDutyCycle.Id;
    public static readonly byte GetFanSpeedCommandId = FanTarget.Id;
    public static readonly byte GetFanInformationCommandId = FanInformation.Id;
    public static readonly byte GetFanDutyCycleCommandId = DutyCycle.Id;
    public static readonly int FanTableDataSize = SetTable.Size;
    public static readonly int MaximumFanTableStages = (FanTableDataSize - TableHeaderLength - 1) / TableStageLength;

    public static byte[] CreateSetFanTableRequest(
        byte classId,
        byte fanId,
        byte thermalCurve,
        IReadOnlyList<BladeThermalFanTableStage> stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        if (stages.Count < 1 || stages.Count > MaximumFanTableStages)
        {
            throw new ArgumentException(
                $"Fan table must contain 1..{MaximumFanTableStages} stages.",
                nameof(stages));
        }

        var arguments = new byte[TableHeaderLength + stages.Count * TableStageLength + 1];
        WriteSelector(arguments, classId, ValidateFanId(fanId), thermalCurve);
        var offset = TableHeaderLength;
        foreach (var stage in stages)
        {
            arguments[offset + Temperature] = stage.Temperature;
            BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(offset + Target), stage.TargetRaw);
            offset += TableStageLength;
        }
        arguments[offset] = TableTerminator;
        return Request(SetTable, arguments);
    }

    public static byte[] CreateSetFanDutyCycleRequest(byte classId, byte fanId, byte speedPercent)
    {
        if (speedPercent > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(speedPercent), "Fan duty cycle must be 0..100 percent.");
        }

        return ScalarRequest(SetDutyCycle, classId, ValidateFanId(fanId), speedPercent);
    }

    public static byte[] CreateSetFanModeRequest(
        byte classId,
        byte fanId,
        byte fanMode,
        byte fanModeValue = 0) =>
        Request(SetMode, ModePayload(classId, ValidateFanId(fanId), ValidateFanMode(fanMode), fanModeValue));

    public static byte[] CreateSetAdvanceFanModeRequest(byte classId, byte fanId, byte fanMode) =>
        ScalarRequest(SetAdvancedMode, classId, ValidateFanId(fanId), ValidateFanMode(fanMode));

    /// <summary>
    /// Compares one 0D:81, 0D:83, or 0D:8D read-back payload with the expected
    /// arguments. The expected arguments are the exact response bytes, not a
    /// converted rpm or temperature value.
    /// </summary>
    public static bool MatchesReadBack(
        ReadOnlySpan<byte> response,
        byte commandId,
        ReadOnlySpan<byte> expectedArguments)
    {
        byte[] request;
        if (commandId == FanInformation.Id && expectedArguments.Length == FanInformation.Size)
            request = BladeThermalProtocol.CreateGetFanInformationRequest();
        else
        {
            var command = commandId == FanTarget.Id ? FanTarget : DutyCycle;
            if (commandId != command.Id || expectedArguments.Length != command.Size) return false;
            request = ScalarRequest(command, expectedArguments[ObjectOffset], expectedArguments[FanOffset]);
        }

        if (!RazerFeatureReport.IsSuccessfulResponse(
                request,
                response,
                checked((byte)expectedArguments.Length)))
        {
            return false;
        }

        return response
            .Slice(RazerFeatureReport.ArgumentsOffset, expectedArguments.Length)
            .SequenceEqual(expectedArguments);
    }

    private static byte ValidateFanId(byte fanId) => fanId switch
    {
        BladeThermalProtocol.CpuFanId or BladeThermalProtocol.GpuFanId => fanId,
        _ => throw new ArgumentOutOfRangeException(nameof(fanId), "Blade thermal fan id must be CPU (0x01) or GPU (0x02)."),
    };

    private static byte ValidateFanMode(byte fanMode) => fanMode <= 0x07
        ? fanMode
        : throw new ArgumentOutOfRangeException(nameof(fanMode), "Fan mode must be one of the rzDevice25 enum values 0..7.");
}

/// <summary>
/// One rzDevice25 table row. Temperature is the middleware's one-byte value;
/// target is the un-scaled 16-bit big-endian value (the JS applies no scale).
/// </summary>
public readonly record struct BladeThermalFanTableStage(
    byte Temperature,
    ushort TargetRaw);
