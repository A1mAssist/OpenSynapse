using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    public static IReadOnlyList<byte> ReadButtonIdList(ReadOnlySpan<byte> response) => ReadIdList(response);

    public static RazerGamepadButtonAssignment ReadButtonAssignment(ReadOnlySpan<byte> response,
        byte expectedProfileId, byte expectedButtonId, RazerGamepadButtonMode expectedMode)
    {
        var layout = Wire.Assignment;
        var data = ReadData(response, layout.Length + AssignmentDataLength);
        var button = layout.ReadByte(data, 1);
        var mode = (RazerGamepadButtonMode)layout.ReadByte(data, 2);
        if (layout.ReadByte(data, 0) != expectedProfileId || button != expectedButtonId || mode != expectedMode)
            throw new InvalidDataException("The gamepad button assignment does not match the requested profile, button and mode.");

        var size = layout.ReadByte(data, 4);
        if (size > AssignmentDataLength)
            throw new InvalidDataException("The gamepad button-assignment data size is out of range.");

        return new(button, mode, DecodeAssignmentFunction(layout.ReadByte(data, 3)), size,
            data.Slice(layout.Length, AssignmentDataLength).ToArray());
    }

    public static byte ReadSensitivity(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId) =>
        ReadScalar(response, controlId, expectedProfileId);

    public static byte ReadVibrationScale(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId) =>
        ReadScalar(response, controlId, expectedProfileId);

    public static byte ReadTriggerMode(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId) =>
        ReadScalar(response, controlId, expectedProfileId);

    public static (byte Start, byte End) ReadTriggerRange(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId)
    {
        var layout = Wire.ProfileControlPair;
        var value = ReadValue(response, controlId, expectedProfileId, layout);
        return (layout.ReadByte(value, 2), layout.ReadByte(value, 3));
    }

    public static IReadOnlyList<byte> ReadControlIdList(ReadOnlySpan<byte> response) => ReadIdList(response);

    public static RazerGamepadAnalogControl ReadAnalogControl(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId)
    {
        var layout = Wire.ProfileControlPair;
        var value = ReadValue(response, controlId, expectedProfileId, layout);
        return new(expectedProfileId, controlId, (RazerGamepadAnalogType)layout.ReadByte(value, 2), layout.ReadByte(value, 3));
    }

    public static ushort ReadAdcMask(ReadOnlySpan<byte> response) =>
        Wire.AdcMask.Read(ReadData(response, Wire.AdcMask.Length), 0);

    public static byte ReadCircularity(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId) =>
        ReadScalar(response, controlId, expectedProfileId);

    public static RazerGamepadDigitalTrigger ReadDigitalTrigger(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId)
    {
        var layout = Wire.ProfileControlPair;
        var value = ReadValue(response, controlId, expectedProfileId, layout);
        return new(layout.ReadByte(value, 2), layout.ReadByte(value, 3) != 0);
    }

    public static byte ReadIgnoreDPadDiagonals(ReadOnlySpan<byte> response, byte expectedProfileId) =>
        ReadOption(response, expectedProfileId);

    public static RazerGamepadSocdMode ReadSocdMode(ReadOnlySpan<byte> response, byte expectedProfileId) =>
        (RazerGamepadSocdMode)ReadOption(response, expectedProfileId);

    public static byte ReadControllerModeSwitch(ReadOnlySpan<byte> response, byte expectedProfileId) =>
        ReadOption(response, expectedProfileId);

    public static byte ReadActiveProfileId(ReadOnlySpan<byte> response) =>
        Wire.Single.ReadByte(ReadData(response, Wire.Single.Length), 0);

    public static RazerGamepadRawInput ReadRawInput(ReadOnlySpan<byte> response)
    {
        var layout = Wire.RawInput;
        var data = ReadData(response, layout.Length);
        return new(layout.Read(data, 0), layout.Read(data, 1), layout.Read(data, 2),
            layout.Read(data, 3), layout.Read(data, 4), layout.Read(data, 5));
    }

    public static int ReadBatteryPercent(ReadOnlySpan<byte> response) =>
        Wire.Pair.ReadByte(ReadData(response, Wire.Pair.Length), 1) * 100 / byte.MaxValue;

    public static RazerGamepadCalibration ReadCalibration(ReadOnlySpan<byte> response)
    {
        var data = ReadData(response, Wire.CalibrationValues + CalibrationValueCount * sizeof(ushort));
        var values = new ushort[CalibrationValueCount];
        for (var index = 0; index < values.Length; index++)
            values[index] = BinaryPrimitives.ReadUInt16BigEndian(data[(Wire.CalibrationValues + index * sizeof(ushort))..]);
        return new(data[Wire.CalibrationSelector], values);
    }

    public static RazerGamepadZones ReadZones(ReadOnlySpan<byte> response, byte controlId, byte expectedProfileId)
    {
        var layout = Wire.Zones;
        var value = ReadValue(response, controlId, expectedProfileId, layout);
        return new(layout.Read(value, 2), layout.Read(value, 3), layout.Read(value, 4), layout.ReadByte(value, 5) != 0);
    }

    private static byte ReadScalar(ReadOnlySpan<byte> response, byte controlId, byte profileId)
    {
        var layout = Wire.ProfileControlValue;
        return layout.ReadByte(ReadValue(response, controlId, profileId, layout), 2);
    }

    private static ReadOnlySpan<byte> ReadValue(ReadOnlySpan<byte> response, byte controlId, byte profileId, FieldLayout layout)
    {
        var value = ReadData(response, layout.Length);
        if (layout.ReadByte(value, 0) != profileId || layout.ReadByte(value, 1) != controlId)
            throw new InvalidDataException($"The gamepad reply does not match profile 0x{profileId:X2} control 0x{controlId:X2}.");
        return value;
    }

    // QueryPreparedAsync already validates the frame status, checksum and command echo.
    private static ReadOnlySpan<byte> ReadData(ReadOnlySpan<byte> response, int minimumLength = 0)
    {
        if (response.Length != RazerFeatureReport.Length)
            throw new ArgumentException($"Razer feature reports must be {RazerFeatureReport.Length} bytes.", nameof(response));

        var length = response[RazerFeatureReport.DataSizeOffset];
        if (length < minimumLength || length > PayloadCapacity)
            throw new InvalidDataException("The gamepad reply has an invalid payload length.");
        return response.Slice(RazerFeatureReport.ArgumentsOffset, length);
    }

    private static IReadOnlyList<byte> ReadIdList(ReadOnlySpan<byte> response)
    {
        var data = ReadData(response, Wire.Single.Length);
        var count = Wire.Single.ReadByte(data, 0);
        if (count > data.Length - Wire.Single.Length)
            throw new InvalidDataException("The gamepad ID list is truncated.");
        return data.Slice(Wire.Single.Length, count).ToArray();
    }

    private static byte ReadOption(ReadOnlySpan<byte> response, byte expectedProfileId)
    {
        var layout = Wire.Pair;
        var value = ReadData(response, layout.Length);
        if (layout.ReadByte(value, 0) != expectedProfileId)
            throw new InvalidDataException($"The gamepad option reply does not match profile 0x{expectedProfileId:X2}.");
        return layout.ReadByte(value, 1);
    }
}
