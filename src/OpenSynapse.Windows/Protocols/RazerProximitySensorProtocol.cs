using OpenSynapse.Core.DevicePacks;
using Sensor = OpenSynapse.Windows.Protocols.RazerAccessoryWire.Sensor;

namespace OpenSynapse.Windows.Protocols;

public sealed record RazerProximitySensorConfiguration(
    byte ClassId,
    byte SensorId,
    IReadOnlyList<byte> Parameters);

public readonly record struct RazerProximitySensorThreshold(
    byte ClassId,
    byte SensorId,
    ushort MaxThreshold,
    ushort MinThreshold,
    ushort OverspeedThreshold);

public readonly record struct RazerProximitySensorState(
    byte ClassId,
    byte SensorId,
    byte State);

public readonly record struct RazerProximitySensorLiftSetting(
    byte ClassId,
    byte SensorId,
    byte LiftMode,
    byte LiftHeight);

public readonly record struct RazerProximitySensorControl(
    byte ClassId,
    byte SensorId,
    byte Type,
    byte Stage);

public readonly record struct RazerHidSensorRotation(
    byte ProfileId,
    bool Enabled,
    int Angle,
    byte RawAngle)
{
    public bool IsAngleValid =>
        RawAngle <= RazerProximitySensorProtocol.MaximumSensorRotationAngle ||
        RawAngle >= RazerProximitySensorProtocol.NegativeSensorRotationAngleBase;
}

/// <summary>
/// Protocol 25 class 0x0B proximity and lift-off commands from the mouse middleware.
/// The command tuples are get configuration [10,11,133], set configuration [10,11,5],
/// set state [3,11,3], set threshold [8,11,2], set lift setting [4,11,11],
/// get lift setting [4,11,139], get control [4,11,137] and set control [4,11,9].
/// </summary>
public static class RazerProximitySensorProtocol
{
    public const int MaximumConfigurationBytes = 8;
    public const int ReadConfigurationBytes = 9;
    public const int PhilipsCalibrationDataBytes = 48;
    public const byte DefaultProximityClassId = 0x00;
    public const byte AvagoProximitySensorId = 0x04;
    public const byte UniversalLiftCutOffMode = 0x01;
    public const byte PresetCalibrationHysteresisMode = 0x04;

    public const byte DefaultAngleTuneProfileId = 0x01;
    /// <summary>
    /// Angle tune is a signed offset wrapped into one byte: raw 0..44 is 0..44 degrees,
    /// raw 212..255 is -44..-1. The firmware accepts no wider range.
    /// </summary>
    public const int MinimumSensorRotationAngle = -44;
    public const int MaximumSensorRotationAngle = 44;
    public const byte NegativeSensorRotationAngleBase = 212;

    public static byte[] CreateGetProximitySensorConfigurationRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Config, classId, sensorId);

    public static byte[] CreateSetProximitySensorConfigurationRequest(
        byte transactionId, byte classId, byte sensorId, ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length > MaximumConfigurationBytes)
            throw new ArgumentOutOfRangeException(nameof(parameters), parameters.Length,
                $"Proximity configuration carries at most {MaximumConfigurationBytes} bytes.");
        return SensorRequest(transactionId, Sensor.SetConfig, classId, sensorId, parameters);
    }

    public static byte[] CreateSetProximitySensorStateRequest(byte transactionId, byte classId, byte sensorId, byte state) =>
        SensorRequest(transactionId, Sensor.SetState, classId, sensorId, [state]);

    public static byte[] CreateGetProximitySensorStateRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.State, classId, sensorId);

    public static byte[] CreateGetProximitySensorThresholdRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Threshold, classId, sensorId);

    public static byte[] CreateGetProximitySensorCalibrationDataRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Calibration, classId, sensorId);

    public static byte[] CreateSetProximitySensorCalibrationDataRequest(
        byte transactionId, byte classId, byte sensorId, ReadOnlySpan<byte> data)
    {
        if (data.Length != PhilipsCalibrationDataBytes)
            throw new ArgumentException("Philips calibration requires twelve big-endian 32-bit fields.", nameof(data));
        return SensorRequest(transactionId, Sensor.SetCalibration, classId, sensorId, data);
    }

    public static byte[] CreateSetProximitySensorCalibrationRequest(
        byte transactionId, byte classId, byte sensorId, ushort sampleRate, ushort sampleCount, ushort measuredResult) =>
        WithWords(transactionId, Sensor.Calibrate, classId, sensorId, Sensor.CalibrationFields, sampleRate, sampleCount, measuredResult);

    public static byte[] CreateSetProximitySensorLiftToTrackCalibrationDataRequest(
        byte transactionId, byte classId, byte sensorId, ReadOnlySpan<byte> data) =>
        SensorRequest(transactionId, Sensor.SetDown, classId, sensorId, data);

    public static byte[] CreateSetProximitySensorTrackToLiftCalibrationDataRequest(
        byte transactionId, byte classId, byte sensorId, ReadOnlySpan<byte> data) =>
        SensorRequest(transactionId, Sensor.SetUp, classId, sensorId, data);

    public static byte[] CreateGetProximitySensorLiftToTrackCalibrationDataRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Down, classId, sensorId);

    public static byte[] CreateGetProximitySensorTrackToLiftCalibrationDataRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Up, classId, sensorId);

    public static byte[] ParseTrackingCalibrationData(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Payload(response, request, Sensor.Down.Size)[Sensor.Values..Sensor.Down.Size].ToArray();

    public static byte[] ParseCalibrationData(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Payload(response, request, Sensor.Calibration.Size)[Sensor.Values..Sensor.Calibration.Size].ToArray();

    private static byte[] SensorRequest(byte transactionId, HidFeatureCommand command,
        byte classId, byte sensorId, ReadOnlySpan<byte> data = default)
    {
        if (data.Length > command.Size - Sensor.Values) throw new ArgumentOutOfRangeException(nameof(data));
        Span<byte> arguments = stackalloc byte[command.Size];
        arguments.Clear();
        arguments[Sensor.Class] = classId;
        arguments[Sensor.Id] = sensorId;
        data.CopyTo(arguments[Sensor.Values..]);
        return RazerFeatureReport.CreateRequest(transactionId, command, arguments);
    }

    private static byte[] WithWords(byte tx, HidFeatureCommand command, byte classId, byte sensorId,
        int[] fields, ushort first, ushort second, ushort third)
    {
        Span<byte> data = stackalloc byte[command.Size - Sensor.Values];
        data.Clear();
        RazerAccessoryProtocol.WriteUInt16BigEndian(data, fields[0] - Sensor.Values, first);
        RazerAccessoryProtocol.WriteUInt16BigEndian(data, fields[1] - Sensor.Values, second);
        RazerAccessoryProtocol.WriteUInt16BigEndian(data, fields[2] - Sensor.Values, third);
        return SensorRequest(tx, command, classId, sensorId, data);
    }

    public static byte[] CreateSetProximitySensorThresholdRequest(
        byte transactionId, byte classId, byte sensorId, ushort maxThreshold, ushort minThreshold, ushort overspeedThreshold) =>
        WithWords(transactionId, Sensor.SetThreshold, classId, sensorId, Sensor.ThresholdFields,
            maxThreshold, minThreshold, overspeedThreshold);

    public static byte[] CreateSetProximitySensorLiftSettingRequest(
        byte transactionId, byte classId, byte sensorId, byte liftMode, byte liftHeight) =>
        RazerAccessoryWire.Encode(transactionId, Sensor.SetLift, [Sensor.Class, Sensor.Id, .. Sensor.LiftFields],
            [classId, sensorId, liftMode, liftHeight]);

    public static byte[] CreateGetProximitySensorLiftSettingRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Lift, classId, sensorId);

    public static byte[] CreateGetProximitySensorControlRequest(byte transactionId, byte classId, byte sensorId) =>
        SensorRequest(transactionId, Sensor.Control, classId, sensorId);

    public static byte[] CreateSetProximitySensorControlRequest(
        byte transactionId, byte classId, byte sensorId, byte type, byte stage) =>
        RazerAccessoryWire.Encode(transactionId, Sensor.SetControl, [Sensor.Class, Sensor.Id, .. Sensor.ControlFields],
            [classId, sensorId, type, stage]);

    public static byte[] CreateGetSensorRotationRequest(byte transactionId, byte profileId = DefaultAngleTuneProfileId) =>
        RazerAccessoryWire.Encode(transactionId, Sensor.Angle, Sensor.AngleFields, [profileId]);

    public static byte[] CreateSetSensorRotationRequest(
        byte transactionId,
        bool enabled,
        int angle,
        byte profileId = DefaultAngleTuneProfileId)
    {
        if (angle is < MinimumSensorRotationAngle or > MaximumSensorRotationAngle)
        {
            throw new ArgumentOutOfRangeException(
                nameof(angle),
                angle,
                $"Sensor rotation must be {MinimumSensorRotationAngle}..{MaximumSensorRotationAngle} degrees.");
        }

        return RazerAccessoryWire.Encode(transactionId, Sensor.SetAngle, Sensor.AngleFields,
            [profileId, enabled ? (byte)1 : (byte)0, unchecked((byte)angle)]);
    }

    public static RazerProximitySensorConfiguration ParseConfiguration(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.Config.Size);
        // 0B:85 declares ten bytes but reads parm0..parm8 from the fixed report buffer.
        return new(arguments[Sensor.Class], arguments[Sensor.Id],
            response.Slice(RazerFeatureReport.ArgumentsOffset + Sensor.Values, Sensor.Parameters).ToArray());
    }

    public static RazerProximitySensorState ParseState(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.State.Size);
        return new(arguments[Sensor.Class], arguments[Sensor.Id], arguments[Sensor.Values]);
    }

    public static RazerProximitySensorThreshold ParseThreshold(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.Threshold.Size);
        var fields = Sensor.ThresholdFields;
        return new(arguments[Sensor.Class], arguments[Sensor.Id],
            (ushort)RazerAccessoryProtocol.ReadUInt16BigEndian(arguments, fields[0]),
            (ushort)RazerAccessoryProtocol.ReadUInt16BigEndian(arguments, fields[1]),
            (ushort)RazerAccessoryProtocol.ReadUInt16BigEndian(arguments, fields[2]));
    }

    public static RazerProximitySensorLiftSetting ParseLiftSetting(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.Lift.Size);
        return new(arguments[Sensor.Class], arguments[Sensor.Id], arguments[Sensor.LiftFields[0]], arguments[Sensor.LiftFields[1]]);
    }

    public static RazerProximitySensorControl ParseControl(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.Control.Size);
        return new(arguments[Sensor.Class], arguments[Sensor.Id], arguments[Sensor.ControlFields[0]], arguments[Sensor.ControlFields[1]]);
    }

    public static RazerHidSensorRotation ParseSensorRotation(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, Sensor.Angle.Size);
        var fields = Sensor.AngleFields;
        var rawAngle = arguments[fields[2]];
        return new(arguments[fields[0]], arguments[fields[1]] != 0,
            rawAngle >= NegativeSensorRotationAngleBase ? rawAngle - 256 : rawAngle, rawAngle);
    }

    internal static bool Acknowledged(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
        RazerFeatureReport.MatchesCommand(request, response) && response[1] == Sensor.Success;

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, byte minimumArguments)
    {
        // The transport rotates transactions. Compare only command, checksum, success and sensor selectors.
        const int offset = RazerFeatureReport.ArgumentsOffset;
        const int size = RazerFeatureReport.DataSizeOffset;
        if (!Acknowledged(request, response) || response[size] < minimumArguments ||
            response[size] > RazerFeatureReport.Length - offset - 2 ||
            (Sensor.VerifiesSelectors(request) && (response[offset + Sensor.Class] != request[offset + Sensor.Class] ||
                response[offset + Sensor.Id] != request[offset + Sensor.Id])))
            throw new InvalidOperationException("Razer proximity sensor returned an invalid or unsuccessful feature report.");
        return response.Slice(offset, response[size]);
    }
}
