using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    public const byte ReportId = 4;
    public const byte CommandClass = 0x0C;
    public const byte ProfileCommandClass = 0x05;
    public const byte ButtonCommandClass = 0x02;

    public static byte[] CreateGetBatteryLevelRequest(byte transactionId) =>
        Create(transactionId, Command.BatteryGet);

    public static byte[] CreateGetControlIdListRequest(byte transactionId) =>
        Create(transactionId, Command.ControlIdsGet);

    public static byte[] CreateGetAnalogControlRequest(byte transactionId, byte profileId, byte controlId, byte index) =>
        Create(transactionId, Command.AnalogControlGet, Wire.ProfileControlPair, [profileId, controlId, index]);

    public static byte[] CreateGetSensitivityRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.SensitivityGet, Wire.ProfileControlValue, [profileId, controlId]);

    public static byte[] CreateSetSensitivityRequest(byte transactionId, byte profileId, byte controlId, byte sensitivity) =>
        Create(transactionId, Command.SensitivitySet, Wire.ProfileControlValue, [profileId, controlId, sensitivity]);

    public static byte[] CreateGetZonesRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.ZonesGet, Wire.Zones, [profileId, controlId]);

    public static byte[] CreateSetZonesRequest(byte transactionId, byte profileId, byte controlId, RazerGamepadZones zones) =>
        Create(transactionId, Command.ZonesSet, Wire.Zones,
            [profileId, controlId, zones.DeadZone, zones.SoftBumper, zones.DeltaThreshold, (ushort)(zones.PreventDoubleDeadZone ? 1 : 0)]);

    public static byte[] CreateGetVibrationScaleRequest(byte transactionId, byte profileId, byte motorId) =>
        Create(transactionId, Command.VibrationGet, Wire.ProfileControlValue, [profileId, motorId]);

    public static byte[] CreateSetVibrationScaleRequest(byte transactionId, byte profileId, byte motorId, byte scale) =>
        Create(transactionId, Command.VibrationSet, Wire.ProfileControlValue, [profileId, motorId, scale]);

    public static byte[] CreateGetTriggerRangeRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.TriggerRangeGet, Wire.ProfileControlPair, [profileId, controlId]);

    public static byte[] CreateSetTriggerRangeRequest(byte transactionId, byte profileId, byte controlId, byte start, byte end) =>
        Create(transactionId, Command.TriggerRangeSet, Wire.ProfileControlPair, [profileId, controlId, start, end]);

    public static byte[] CreateGetTriggerModeRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.TriggerModeGet, Wire.ProfileControlValue, [profileId, controlId]);

    public static byte[] CreateSetTriggerModeRequest(byte transactionId, byte profileId, byte controlId, byte mode) =>
        Create(transactionId, Command.TriggerModeSet, Wire.ProfileControlValue, [profileId, controlId, mode]);

    public static byte[] CreateGetAdcMaskRequest(byte transactionId) => Create(transactionId, Command.AdcMaskGet);

    public static byte[] CreateSetAdcMaskRequest(byte transactionId, ushort mask) =>
        Create(transactionId, Command.AdcMaskSet, Wire.AdcMask, [mask]);

    public static byte[] CreateGetCircularityRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.CircularityGet, Wire.ProfileControlValue, [profileId, controlId]);

    public static byte[] CreateSetCircularityRequest(byte transactionId, byte profileId, byte controlId, RazerGamepadCircularity option) =>
        Create(transactionId, Command.CircularitySet, Wire.ProfileControlValue, [profileId, controlId, (byte)option]);

    public static byte[] CreateGetDigitalTriggerRequest(byte transactionId, byte profileId, byte controlId) =>
        Create(transactionId, Command.DigitalTriggerGet, Wire.ProfileControlPair, [profileId, controlId]);

    public static byte[] CreateSetDigitalTriggerRequest(byte transactionId, byte profileId, byte controlId, RazerGamepadDigitalTrigger trigger) =>
        Create(transactionId, Command.DigitalTriggerSet, Wire.ProfileControlPair,
            [profileId, controlId, trigger.ActuationPoint, (ushort)(trigger.IsRapidTrigger ? 1 : 0)]);

    public static byte[] CreateGetIgnoreDPadDiagonalsRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.IgnoreDPadDiagonalsGet, Wire.Pair, [profileId]);

    public static byte[] CreateSetIgnoreDPadDiagonalsRequest(byte transactionId, byte profileId, bool enabled) =>
        Create(transactionId, Command.IgnoreDPadDiagonalsSet, Wire.Pair, [profileId, (ushort)(enabled ? 1 : 0)]);

    public static byte[] CreateGetSocdRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.SocdGet, Wire.Pair, [profileId]);

    public static byte[] CreateSetSocdRequest(byte transactionId, byte profileId, RazerGamepadSocdMode mode) =>
        Create(transactionId, Command.SocdSet, Wire.Pair, [profileId, (byte)mode]);

    public static byte[] CreateGetControllerModeSwitchRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.ControllerModeSwitchGet, Wire.Pair, [profileId]);

    public static byte[] CreateSetControllerModeSwitchRequest(byte transactionId, byte profileId, byte option) =>
        Create(transactionId, Command.ControllerModeSwitchSet, Wire.Pair, [profileId, option]);

    public static byte[] CreateGetActiveProfileIdRequest(byte transactionId) => Create(transactionId, Command.ActiveProfileGet);

    public static byte[] CreateGetButtonIdListRequest(byte transactionId) => Create(transactionId, Command.ButtonIdsGet);

    /// <summary>Maps the UI vibration steps to the middleware's 0..100 wire values.</summary>
    public static byte ToVibrationScale(byte index) => Wire.VibrationScales[Math.Min(index, Wire.VibrationScales.Count - 1)];

    /// <summary>Maps a raw 0..100 wire value back to the nearest UI step.</summary>
    public static byte ToVibrationIndex(byte scale)
    {
        var steps = Wire.VibrationScales;
        var best = 0;
        for (var index = 1; index < steps.Count; index++)
        {
            if (Math.Abs(scale - steps[index]) < Math.Abs(scale - steps[best])) best = index;
        }
        return (byte)best;
    }

    public static byte[] CreateGetButtonAssignmentRequest(
        byte transactionId, byte profileId, byte buttonId, RazerGamepadButtonMode mode) =>
        Create(transactionId, Command.ButtonAssignmentGet, Wire.Assignment, [profileId, buttonId, (byte)mode]);

    public static byte[] CreateSetButtonAssignmentRequest(
        byte transactionId, byte profileId, byte buttonId, RazerGamepadButtonMode mode,
        RazerGamepadFunction function, byte dataSize, ReadOnlySpan<byte> data)
    {
        if (dataSize > AssignmentDataLength || data.Length > AssignmentDataLength || data.Length < dataSize)
            throw new ArgumentException($"Button-assignment data is limited to {AssignmentDataLength} bytes.", nameof(data));

        var arguments = new byte[Wire.Commands[Command.ButtonAssignmentSet].Size];
        Wire.Assignment.Write(arguments, [profileId, buttonId, (byte)mode, EncodeAssignmentFunction(function), dataSize]);
        data.CopyTo(arguments.AsSpan(Wire.Assignment.Length));
        return Create(transactionId, Command.ButtonAssignmentSet, arguments);
    }

    /// <summary>The middleware sends the command tuple itself as the raw-input argument block.</summary>
    public static byte[] CreateGetRawInputRequest(byte transactionId)
    {
        var spec = Wire.Commands[Command.RawInputGet];
        return Create(transactionId, Command.RawInputGet, [spec.Size, spec.Class, spec.Id]);
    }

    public static byte[] CreateGetCalibrationRequest(byte transactionId, RazerGamepadCalibrationControl control)
    {
        var arguments = new byte[Wire.Commands[Command.CalibrationGet].Size];
        arguments[Wire.CalibrationSelector] = (byte)control;
        return Create(transactionId, Command.CalibrationGet, arguments);
    }

    public static byte[] CreateSetCalibrationRequest(byte transactionId, RazerGamepadCalibration calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (calibration.Values.Count != CalibrationValueCount)
            throw new ArgumentException($"Calibration must contain {CalibrationValueCount} 16-bit values.", nameof(calibration));
        if (!Wire.CalibrationBlocks.TryGetValue(calibration.AnalogId, out var block))
            throw new ArgumentOutOfRangeException(nameof(calibration), "Unknown calibration control.");

        var arguments = new byte[Wire.Commands[Command.CalibrationSet].Size];
        arguments[Wire.CalibrationSelector] = calibration.AnalogId;
        for (var index = block.First; index < block.First + block.Count; index++)
            BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.CalibrationValues + index * sizeof(ushort)), calibration.Values[index]);
        return Create(transactionId, Command.CalibrationSet, arguments);
    }
}
