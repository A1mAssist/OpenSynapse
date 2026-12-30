using System.Buffers.Binary;
using Wire = OpenSynapse.Windows.Protocols.RazerAnalogWire;

namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerAnalogActuationPoint(
    byte KeyId,
    ushort ThresholdH,
    ushort ThresholdL);

public readonly record struct RazerAnalogRapidTrigger(
    byte KeyId,
    bool Enabled,
    ushort UpSensitivity,
    ushort DownSensitivity);

public readonly record struct RazerAnalogModTapAssignment(
    byte KeyId,
    bool Enabled,
    byte KeyCode,
    byte HoldTime);

public sealed record RazerAnalogKeyAssignment(
    byte KeyId,
    RazerButtonAssignmentMode Mode,
    RazerButtonFunctionType FunctionId,
    byte DataSize,
    IReadOnlyList<byte> Data);

public readonly record struct RazerAnalogKeyAssignmentSelector(
    byte KeyId,
    RazerButtonAssignmentMode Mode);

public sealed record RazerAnalogKeyActuationTable(
    byte DataType,
    byte ClassId,
    IReadOnlyList<RazerAnalogActuationPoint> Points);

public sealed record RazerAnalogKeyRapidTriggerTable(
    byte DataType,
    byte ClassId,
    IReadOnlyList<RazerAnalogRapidTrigger> Entries);

public sealed record RazerAnalogKeyModTapTable(
    byte ClassId,
    IReadOnlyList<RazerAnalogModTapAssignment> Entries);

public sealed record RazerAnalogKeyAssignmentTable(
    byte ClassId,
    IReadOnlyList<RazerAnalogKeyAssignment> Entries);

public readonly record struct RazerAnalogKeyContinuousRapidTrigger(byte ClassId, bool Enabled);

public readonly record struct RazerAnalogKeyBottomDeadZone(byte ClassId, byte Value);

public readonly record struct RazerAnalogKeyKillSwitch(
    byte ClassId,
    bool Enabled,
    byte KeyId1,
    byte KeyId2);

/// <summary>
/// Protocol 2 analog-keyboard commands from the Huntsman V3 Pro and Mako middleware.
/// The tuple's first byte sizes the middleware's staging buffer, not the wire length:
/// list commands send 2 + stride * count (or 1 + stride * count) bytes instead.
/// </summary>
public static partial class RazerAnalogKeyProtocol
{
    public static int MaxActuationPoints => Wire.Actuation.MaxRows;
    public static int MaxRapidTriggerKeys => Wire.RapidTrigger.MaxRows;
    public static int MaxModTapAssignments => Wire.ModTap.MaxRows;
    public static int MaxKeyAssignments => RazerHidMappingProtocol.MaxBatch;
    public static int MaxActuationPointsFor(ushort productId) => Wire.ReadBatch(productId, Wire.Actuation);
    public static int MaxRapidTriggerKeysFor(ushort productId) => Wire.ReadBatch(productId, Wire.RapidTrigger);

    private static byte Flag(bool enabled) => enabled ? (byte)1 : (byte)0;

    private static byte[] ReadKeys(RazerAnalogCommand command, byte transactionId, ReadOnlySpan<byte> header,
        IReadOnlyList<byte> keyIds)
    {
        ArgumentNullException.ThrowIfNull(keyIds);
        var data = command.Payload(header, keyIds.Count);
        for (var i = 0; i < keyIds.Count; i++) data[command.Offset(i) + command.Row[0]] = keyIds[i];
        return command.Request(transactionId, false, data);
    }

    public static byte[] CreateGetMultiAnalogKeyActuationPointRequest(
        byte transactionId, byte dataType, byte classId, IReadOnlyList<byte> keyIds) =>
        ReadKeys(Wire.Actuation, transactionId, [dataType, classId], keyIds);

    public static byte[] CreateSetMultiAnalogKeyActuationPointRequest(
        byte transactionId, byte dataType, byte classId, IReadOnlyList<RazerAnalogActuationPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var command = Wire.Actuation;
        var data = command.Payload([dataType, classId], points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var entry = points[i];
            var row = data.AsSpan(command.Offset(i), command.Stride);
            row[command.Row[0]] = entry.KeyId;
            BinaryPrimitives.WriteUInt16BigEndian(row[command.Row[1]..], entry.ThresholdH);
            BinaryPrimitives.WriteUInt16BigEndian(row[command.Row[2]..], entry.ThresholdL);
        }
        return command.Request(transactionId, true, data);
    }

    public static RazerAnalogKeyActuationTable ParseMultiAnalogKeyActuationPoints(ReadOnlySpan<byte> response)
    {
        var command = Wire.Actuation;
        var data = command.Read(response);
        var entries = new RazerAnalogActuationPoint[(data.Length - command.Header.Length) / command.Stride];
        for (var i = 0; i < entries.Length; i++)
        {
            var row = data.Slice(command.Offset(i), command.Stride);
            entries[i] = new(row[command.Row[0]],
                BinaryPrimitives.ReadUInt16BigEndian(row[command.Row[1]..]),
                BinaryPrimitives.ReadUInt16BigEndian(row[command.Row[2]..]));
        }
        return new(data[command.Header[0]], data[command.Header[1]], entries);
    }

    public static byte[] CreateGetMultiAnalogKeyRapidTriggerRequest(
        byte transactionId, byte dataType, byte classId, IReadOnlyList<byte> keyIds) =>
        ReadKeys(Wire.RapidTrigger, transactionId, [dataType, classId], keyIds);

    public static byte[] CreateSetMultiAnalogKeyRapidTriggerRequest(
        byte transactionId, byte dataType, byte classId, IReadOnlyList<RazerAnalogRapidTrigger> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var command = Wire.RapidTrigger;
        var data = command.Payload([dataType, classId], settings.Count);
        for (var i = 0; i < settings.Count; i++)
        {
            var entry = settings[i];
            var row = data.AsSpan(command.Offset(i), command.Stride);
            row[command.Row[0]] = entry.KeyId;
            row[command.Row[1]] = Flag(entry.Enabled);
            BinaryPrimitives.WriteUInt16BigEndian(row[command.Row[2]..], entry.UpSensitivity);
            BinaryPrimitives.WriteUInt16BigEndian(row[command.Row[3]..], entry.DownSensitivity);
        }
        return command.Request(transactionId, true, data);
    }

    public static RazerAnalogKeyRapidTriggerTable ParseMultiAnalogKeyRapidTriggers(ReadOnlySpan<byte> response)
    {
        var command = Wire.RapidTrigger;
        var data = command.Read(response);
        var entries = new RazerAnalogRapidTrigger[(data.Length - command.Header.Length) / command.Stride];
        for (var i = 0; i < entries.Length; i++)
        {
            var row = data.Slice(command.Offset(i), command.Stride);
            entries[i] = new(row[command.Row[0]], row[command.Row[1]] != 0,
                BinaryPrimitives.ReadUInt16BigEndian(row[command.Row[2]..]),
                BinaryPrimitives.ReadUInt16BigEndian(row[command.Row[3]..]));
        }
        return new(data[command.Header[0]], data[command.Header[1]], entries);
    }

    public static byte[] CreateGetMultiModTapKeyAssignmentRequest(
        byte transactionId, byte classId, IReadOnlyList<byte> keyIds) =>
        ReadKeys(Wire.ModTap, transactionId, [classId], keyIds);

    public static byte[] CreateSetMultiModTapKeyAssignmentRequest(
        byte transactionId, byte classId, IReadOnlyList<RazerAnalogModTapAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var command = Wire.ModTap;
        var data = command.Payload([classId], assignments.Count);
        for (var i = 0; i < assignments.Count; i++)
        {
            var entry = assignments[i];
            var row = data.AsSpan(command.Offset(i), command.Stride);
            row[command.Row[0]] = entry.KeyId;
            row[command.Row[1]] = Flag(entry.Enabled);
            row[command.Row[2]] = entry.KeyCode;
            row[command.Row[3]] = entry.HoldTime;
        }
        return command.Request(transactionId, true, data);
    }

    public static RazerAnalogKeyModTapTable ParseMultiModTapKeyAssignments(ReadOnlySpan<byte> response)
    {
        var command = Wire.ModTap;
        var data = command.Read(response);
        var entries = new RazerAnalogModTapAssignment[(data.Length - command.Header.Length) / command.Stride];
        for (var i = 0; i < entries.Length; i++)
        {
            var row = data.Slice(command.Offset(i), command.Stride);
            entries[i] = new(row[command.Row[0]], row[command.Row[1]] != 0, row[command.Row[2]], row[command.Row[3]]);
        }
        return new(data[command.Header[0]], entries);
    }

    public static byte[] CreateGetAnalogKeyContinuousRapidTriggerRequest(byte transactionId, byte classId) =>
        Wire.Continuous.Get(transactionId, [classId]);

    public static byte[] CreateSetAnalogKeyContinuousRapidTriggerRequest(byte transactionId, byte classId, bool enabled) =>
        Wire.Continuous.Set(transactionId, [classId, Flag(enabled)]);

    public static RazerAnalogKeyContinuousRapidTrigger ParseAnalogKeyContinuousRapidTrigger(ReadOnlySpan<byte> response)
    {
        var command = Wire.Continuous;
        var data = command.Read(response);
        return new(data[command.Header[0]], data[command.Header[1]] != 0);
    }

    public static byte[] CreateGetMultiKeyAssignmentRequest(
        byte transactionId,
        byte classId,
        IReadOnlyList<RazerAnalogKeyAssignmentSelector> selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        if (selectors.Count > MaxKeyAssignments)
        {
            throw new ArgumentOutOfRangeException(nameof(selectors), $"At most {MaxKeyAssignments} selectors fit.");
        }

        var layout = RazerHidMappingProtocol.Assignment;
        var arguments = new byte[1 + selectors.Count * layout.Stride];
        arguments[0] = classId;
        for (var index = 0; index < selectors.Count; index++)
        {
            var selector = selectors[index];
            layout.WriteSelector(arguments.AsSpan(1 + index * layout.Stride), selector.KeyId, (byte)selector.Mode);
        }

        var command = RazerHidMappingProtocol.GetMultiKey;
        return RazerFeatureReport.CreateRequest(transactionId, (byte)arguments.Length, command.Class, command.Id, arguments);
    }

    public static byte[] CreateSetMultiKeyAssignmentRequest(
        byte transactionId,
        byte classId,
        IReadOnlyList<RazerAnalogKeyAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count > MaxKeyAssignments)
        {
            throw new ArgumentOutOfRangeException(nameof(assignments), $"At most {MaxKeyAssignments} assignments fit.");
        }

        var layout = RazerHidMappingProtocol.Assignment;
        var arguments = new byte[1 + assignments.Count * layout.Stride];
        arguments[0] = classId;
        for (var index = 0; index < assignments.Count; index++)
        {
            var assignment = assignments[index];
            if (assignment.Data.Count > layout.MaxData)
            {
                throw new ArgumentOutOfRangeException(nameof(assignments), "Each assignment carries at most 5 data bytes.");
            }

            var slot = arguments.AsSpan(1 + index * layout.Stride, layout.Stride);
            layout.Write(slot, assignment.KeyId, (byte)assignment.Mode, (byte)assignment.FunctionId, assignment.DataSize, []);
            for (var dataIndex = 0; dataIndex < assignment.Data.Count; dataIndex++)
            {
                slot[layout.Data + dataIndex] = assignment.Data[dataIndex];
            }
        }

        var command = RazerHidMappingProtocol.SetMultiKey;
        return RazerFeatureReport.CreateRequest(transactionId, (byte)arguments.Length, command.Class, command.Id, arguments);
    }

    public static RazerAnalogKeyAssignmentTable ParseMultiKeyAssignments(ReadOnlySpan<byte> response)
    {
        var data = RazerHidStandardProtocol.Arguments(response, 1);
        var layout = RazerHidMappingProtocol.Assignment;
        RequireStride(data.Length - 1, layout.Stride, "key assignments");
        var entries = new List<RazerAnalogKeyAssignment>((data.Length - 1) / layout.Stride);
        for (var offset = 1; offset < data.Length; offset += layout.Stride)
        {
            var slot = data.Slice(offset, layout.Stride);
            entries.Add(new RazerAnalogKeyAssignment(
                slot[layout.Id], (RazerButtonAssignmentMode)slot[layout.Mode], (RazerButtonFunctionType)slot[layout.Action],
                slot[layout.Size], slot[layout.Data..].ToArray()));
        }

        return new RazerAnalogKeyAssignmentTable(data[0], entries);
    }

    public static byte[] CreateGetAnalogKeyBottomDeadZoneRequest(byte transactionId, byte classId) =>
        Wire.BottomZone.Get(transactionId, [classId]);

    public static byte[] CreateSetAnalogKeyBottomDeadZoneRequest(byte transactionId, byte classId, byte bottomDeadZone) =>
        Wire.BottomZone.Set(transactionId, [classId, bottomDeadZone]);

    public static RazerAnalogKeyBottomDeadZone ParseAnalogKeyBottomDeadZone(ReadOnlySpan<byte> response)
    {
        var command = Wire.BottomZone;
        var data = command.Read(response);
        return new(data[command.Header[0]], data[command.Header[1]]);
    }

    public static byte[] CreateGetAnalogReportModeRequest(byte transactionId) => Wire.ReportMode.Get(transactionId);

    public static byte[] CreateSetAnalogReportModeRequest(byte transactionId, byte reportMode) =>
        Wire.ReportMode.Set(transactionId, [reportMode]);

    public static byte ParseAnalogReportMode(ReadOnlySpan<byte> response) =>
        Wire.ReportMode.Read(response)[Wire.ReportMode.Header[0]];

    public static byte[] CreateGetKeyboardKillSwitchRequest(byte transactionId, byte classId) =>
        Wire.KillSwitch.Get(transactionId, [classId]);

    public static byte[] CreateSetKeyboardKillSwitchRequest(
        byte transactionId, byte classId, bool enabled, byte keyId1, byte keyId2) =>
        Wire.KillSwitch.Set(transactionId, [classId, Flag(enabled), keyId1, keyId2]);

    public static RazerAnalogKeyKillSwitch ParseKeyboardKillSwitch(ReadOnlySpan<byte> response)
    {
        var command = Wire.KillSwitch;
        var data = command.Read(response);
        var header = command.Header;
        return new(data[header[0]], data[header[1]] != 0, data[header[2]], data[header[3]]);
    }

    public static double UnitsPerMillimeter { get; } = Wire.Definition["thresholdUnitsPerMillimeter"].Integer(1, ushort.MaxValue / 4);
    private static readonly double BottomUnits = Wire.Definition["bottomUnitsPerMillimeter"].Integer(1, byte.MaxValue);
    public const double MinimumMillimeters = 0.1d;
    public const double MaximumMillimeters = 4.0d;
    public const byte MinimumBottomDeadZone = 1;
    public const byte MaximumBottomDeadZone = 10;

    public static byte ToBottomDeadZone(double millimeters) =>
        (byte)Math.Round(Math.Clamp(millimeters * BottomUnits, MinimumBottomDeadZone, MaximumBottomDeadZone),
            MidpointRounding.AwayFromZero);

    public static double BottomDeadZoneMillimeters(byte value) => value / BottomUnits;

    public static ushort ToThreshold(double millimeters) =>
        (ushort)Math.Round(Math.Clamp(millimeters, MinimumMillimeters, MaximumMillimeters) * UnitsPerMillimeter,
            MidpointRounding.AwayFromZero);

    public static double ToMillimeters(ushort threshold) => threshold / UnitsPerMillimeter;

    private static void RequireStride(int length, int stride, string name)
    {
        if (length % stride != 0)
        {
            throw new InvalidDataException($"Razer response has a partial {name} record.");
        }
    }
}
