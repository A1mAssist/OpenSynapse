using OpenSynapse.Windows.Devices;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed record RazerHidButtonAssignment(
    byte ButtonId,
    byte Mode,
    byte FunctionId,
    IReadOnlyList<byte> Data)
{
    public RazerAnalogActuation? Actuation { get; init; }
    /// <summary>Analog keyboards keep the actuation band that belonged to the key.</summary>
    public byte ThresholdL { get; init; }

    public byte ThresholdH { get; init; }
}

/// <summary>
/// Onboard button assignment (class 0x02, commands 0x84 / 0x8C / 0x0C) as the Razer
/// middleware sends it: profile id, button id, mapping mode, function id and up to five
/// data bytes inside an 80-byte report. Single assignments declare the middleware's
/// 10-byte payload; list commands keep the full report size.
/// </summary>
internal static class RazerHidMappingProtocol
{
    internal const byte TransactionId = 0x1F;
    internal const byte ProfileId = 0x01;
    internal const int ReportDataSize = 80;
    internal const byte SingleAssignmentDataSize = 10;
    internal const byte NormalMode = 0x00;
    internal const byte HypershiftMode = 0x01;
    private const byte MappingClass = 0x02;
    private const byte GetButtonListCommand = 0x84;
    private const byte GetKeyAssignmentListCommand = 0x8F;
    private const byte GetAssignmentCommand = 0x8C;
    private const byte SetAssignmentCommand = 0x0C;
    private const byte GetKeyAssignmentCommand = 0x8D;
    private const byte SetKeyAssignmentCommand = 0x0D;
    private const byte GetMultiKeyAssignmentCommand = 0x9E;
    private const byte SetMultiKeyAssignmentCommand = 0x1E;
    private const byte GetAnalogKeyAssignmentCommand = 0x92;
    private const byte SetAnalogKeyAssignmentCommand = 0x12;
    private const byte GetActiveKeymapCommand = 0xB6;
    private const byte GetObmKeymapCommand = 0xB7;
    private const byte SetObmKeymapCommand = 0x37;
    private const int MultiKeyAssignmentStride = 9;

    internal static RazerHidRequest GetButtonList() => new(
        "mapping.getButtonList",
        RazerFeatureReport.CreateRequest(
            TransactionId, ReportDataSize, MappingClass, GetButtonListCommand, []));

    /// <summary>
    /// Keyboards list their key table with 0x8F. The 0x84 button list also carries
    /// modifier buttons that 0x8D rejects, so it cannot drive keyboard rows.
    /// </summary>
    internal static RazerHidRequest GetKeyAssignmentList(byte profileId, byte mode) => new(
        "mapping.getKeyAssignmentList",
        RazerFeatureReport.CreateRequest(
            TransactionId, ReportDataSize, MappingClass, GetKeyAssignmentListCommand,
            new[] { profileId, mode, (byte)0 }));

    internal static RazerHidRequest GetAssignment(byte profileId, byte buttonId, byte mode) => new(
        "mapping.getAssignment",
        RazerFeatureReport.CreateRequest(
            TransactionId, SingleAssignmentDataSize, MappingClass, GetAssignmentCommand,
            new[] { profileId, buttonId, mode }));

    /// <summary>Keyboards read and write the key table (0x8D/0x0D), not the button table.</summary>
    internal static RazerHidRequest GetKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte dataSize = SingleAssignmentDataSize) => new(
        "mapping.getKeyAssignment",
        RazerFeatureReport.CreateRequest(
            TransactionId, dataSize, MappingClass, GetKeyAssignmentCommand,
            new[] { profileId, keyId, mode }));

    /// <summary>
    /// Huntsman V3 Pro firmware rejects 0x8D for modifier and navigation keys. Synapse
    /// reads every key through the multi-key table instead, one nine-byte slot per key.
    /// </summary>
    internal static RazerHidRequest GetMultiKeyAssignment(byte profileId, byte keyId, byte mode)
    {
        var arguments = new byte[1 + MultiKeyAssignmentStride];
        arguments[0] = profileId;
        arguments[1] = keyId;
        arguments[2] = mode;
        return new RazerHidRequest(
            "mapping.getMultiKeyAssignment",
            RazerFeatureReport.CreateRequest(
                TransactionId, (byte)arguments.Length, MappingClass,
                GetMultiKeyAssignmentCommand, arguments));
    }

    /// <summary>
    /// Synapse reads the multi-key table in batches of eight {keyId, mode} slots,
    /// declaring 1 + 9 * count bytes. One request instead of eight keeps the HID
    /// channel free enough for software lighting while the page loads.
    /// </summary>
    internal static RazerHidRequest GetMultiKeyAssignments(
        byte profileId,
        IReadOnlyList<byte> keyIds,
        byte mode)
    {
        if (keyIds.Count is 0 or > 8)
            throw new ArgumentOutOfRangeException(nameof(keyIds));
        var arguments = new byte[1 + MultiKeyAssignmentStride * keyIds.Count];
        arguments[0] = profileId;
        for (var index = 0; index < keyIds.Count; index++)
        {
            arguments[1 + MultiKeyAssignmentStride * index] = keyIds[index];
            arguments[2 + MultiKeyAssignmentStride * index] = mode;
        }
        return new RazerHidRequest(
            "mapping.getMultiKeyAssignments",
            RazerFeatureReport.CreateRequest(
                TransactionId, (byte)arguments.Length, MappingClass,
                GetMultiKeyAssignmentCommand, arguments));
    }

    internal static RazerHidRequest GetAnalogKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte dataSize = SingleAssignmentDataSize) => new(
        "mapping.getAnalogKeyAssignment",
        RazerFeatureReport.CreateRequest(
            TransactionId, dataSize, MappingClass, GetAnalogKeyAssignmentCommand,
            new[] { profileId, keyId, mode }));

    /// <summary>02EB selects its active keymap before accessing the assignment table.</summary>
    internal static RazerHidRequest GetActiveKeymap(byte profileId) => new(
        "mapping.getActiveKeymap",
        RazerFeatureReport.CreateRequest(
            TransactionId, 2, MappingClass, GetActiveKeymapCommand, new[] { profileId, (byte)0 }));

    /// <summary>
    /// Synapse selects an OBM keymap before it reads any assignment table.
    /// The keypad engine rejects reads with 0x05 while the target keymap is unset.
    /// </summary>
    internal static RazerHidRequest GetObmKeymap() => new(
        "mapping.getObmKeymap",
        RazerFeatureReport.CreateRequest(
            TransactionId, 1, MappingClass, GetObmKeymapCommand, []));

    internal static RazerHidRequest SetObmKeymap(byte keymapId) => new(
        "mapping.setObmKeymap",
        RazerFeatureReport.CreateRequest(
            TransactionId, 1, MappingClass, SetObmKeymapCommand, new[] { keymapId }));

    internal static RazerHidRequest SetAssignment(
        byte profileId,
        byte buttonId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data) =>
        CreateAssignmentRequest(
            "mapping.setAssignment", SetAssignmentCommand, profileId, buttonId, mode, functionId, data);

    internal static RazerHidRequest SetKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data,
        byte dataSize = SingleAssignmentDataSize) =>
        CreateAssignmentRequest(
            "mapping.setKeyAssignment", SetKeyAssignmentCommand, profileId, keyId, mode, functionId,
            data, dataSize);

    internal static RazerHidRequest SetMultiKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data)
    {
        if (data.Length > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        var arguments = new byte[1 + MultiKeyAssignmentStride];
        arguments[0] = profileId;
        arguments[1] = keyId;
        arguments[2] = mode;
        arguments[3] = functionId;
        arguments[4] = (byte)data.Length;
        data.CopyTo(arguments.AsSpan(5));
        return new RazerHidRequest(
            "mapping.setMultiKeyAssignment",
            RazerFeatureReport.CreateRequest(
                TransactionId, (byte)arguments.Length, MappingClass,
                SetMultiKeyAssignmentCommand, arguments));
    }

    internal static RazerHidRequest SetAnalogKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte thresholdL,
        byte thresholdH,
        byte functionId,
        ReadOnlySpan<byte> data,
        byte dataSize = SingleAssignmentDataSize)
    {
        if (data.Length > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        Span<byte> arguments = stackalloc byte[7 + data.Length];
        arguments[0] = profileId;
        arguments[1] = keyId;
        arguments[2] = mode;
        arguments[3] = thresholdL;
        arguments[4] = thresholdH;
        arguments[5] = functionId;
        arguments[6] = (byte)data.Length;
        data.CopyTo(arguments[7..]);
        return new RazerHidRequest(
            "mapping.setAnalogKeyAssignment",
            RazerFeatureReport.CreateRequest(
                TransactionId, Math.Max(dataSize, (byte)arguments.Length),
                MappingClass, SetAnalogKeyAssignmentCommand, arguments));
    }

    private static RazerHidRequest CreateAssignmentRequest(
        string builderName,
        byte command,
        byte profileId,
        byte id,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data,
        byte dataSize = SingleAssignmentDataSize)
    {
        if (data.Length > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        Span<byte> arguments = stackalloc byte[5 + data.Length];
        arguments[0] = profileId;
        arguments[1] = id;
        arguments[2] = mode;
        arguments[3] = functionId;
        arguments[4] = (byte)data.Length;
        data.CopyTo(arguments[5..]);
        return new RazerHidRequest(
            builderName,
            RazerFeatureReport.CreateRequest(
                TransactionId, dataSize, MappingClass, command, arguments));
    }

    internal static IReadOnlyList<byte> ParseButtonList(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 1);
        var count = Math.Min((int)arguments[0], arguments.Length - 1);
        var ids = new List<byte>(count);
        for (var index = 0; index < count; index++)
        {
            ids.Add(arguments[1 + index]);
        }
        return ids;
    }

    /// <summary>The reply is [classId, mode, keyId...]; the first two bytes are not ids.</summary>
    internal static IReadOnlyList<byte> ParseKeyAssignmentList(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 2);
        return arguments.Length <= 2 ? [] : arguments[2..].ToArray();
    }

    /// <summary>
    /// A key table is a flat list of unique HID usage ids. Some firmware answers 0x8F
    /// with assignment records after a driver rebind; they must not become mapping rows.
    /// </summary>
    internal static bool IsValidKeyIdList(IReadOnlyList<byte> ids) =>
        ids.Count > 0 &&
        ids.All(id => id != 0) &&
        ids.Distinct().Count() == ids.Count;

    internal static RazerHidButtonAssignment ParseAssignment(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 5);
        var buttonTable = response[RazerFeatureReport.CommandIdOffset] == GetAssignmentCommand;
        var size = (int)arguments[4];
        if (size == 1 && arguments.Length > 5)
        {
            // Some mouse firmware reports size 1 for fixed-width actions; Synapse reads their full data fields.
            size = arguments[3] switch
            {
                RazerHidMappingFunctions.KeyCode => 2,
                RazerHidMappingFunctions.MediaKeys when buttonTable => 2,
                RazerHidMappingFunctions.TurboModeKey => 4,
                RazerHidMappingFunctions.TurboModeButton => 3,
                RazerHidMappingFunctions.Dpi when arguments[5] == 5 => 5,
                _ => size,
            };
        }
        if (size > 5 || arguments.Length < 5 + size)
        {
            throw new InvalidDataException("RazerHid returned an invalid button assignment data length.");
        }
        var data = arguments.Slice(5, size).ToArray();
        // Synapse decodes Off without consuming its fixed-width data field.
        // Firmware may count zero padding as data; keep canonical Off empty
        // without accepting nonzero bytes as a valid disabled assignment.
        if (arguments[3] == RazerHidMappingFunctions.Off && data.All(static value => value == 0))
            data = [];
        return new RazerHidButtonAssignment(
            arguments[1],
            arguments[2],
            arguments[3],
            buttonTable ? NormalizeButtonData(arguments[3], data) : data);
    }

    // Synapse identifies HyperShift by function 0x0C. Some mice echo 00 for the 01 it writes.
    internal static byte[] NormalizeButtonData(byte functionId, byte[] data) =>
        functionId == RazerHidMappingFunctions.ModeButtonkey && data is [0] ? [1] : data;

    internal static byte[]? PrepareAssignmentData(bool mouse, byte functionId, byte[] data)
    {
        if (!mouse) return data;
        // Older snapshots kept just the high byte. Leave the onboard action intact rather than guess.
        if (functionId == RazerHidMappingFunctions.MediaKeys && data.Length == 1) return null;
        return NormalizeButtonData(functionId, data);
    }

    /// <summary>The reply is [classId, keyId, mode, functionId, dataSize, data[5]] per key.</summary>
    internal static RazerHidButtonAssignment ParseMultiKeyAssignment(
        ReadOnlySpan<byte> response,
        byte keyId,
        byte mode)
    {
        var assignments = ParseMultiKeyAssignments(response, [keyId], mode);
        return assignments.TryGetValue(keyId, out var assignment)
            ? assignment
            : throw new InvalidDataException(
                $"RazerHid did not return key 0x{keyId:X2} layer {mode} in the multi-key assignment table.");
    }

    /// <summary>
    /// The reply is [classId, {keyId, mode, functionId, dataSize, data[5]} x n].
    /// Firmware may omit a key; callers fall back to a single-key read for those.
    /// </summary>
    internal static IReadOnlyDictionary<byte, RazerHidButtonAssignment> ParseMultiKeyAssignments(
        ReadOnlySpan<byte> response,
        IReadOnlyList<byte> keyIds,
        byte mode)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 10);
        var requested = keyIds.ToHashSet();
        var assignments = new Dictionary<byte, RazerHidButtonAssignment>(keyIds.Count);
        for (var offset = 1; offset + MultiKeyAssignmentStride <= arguments.Length;
             offset += MultiKeyAssignmentStride)
        {
            var keyId = arguments[offset];
            if (arguments[offset + 1] != mode || !requested.Contains(keyId))
                continue;

            var size = arguments[offset + 3];
            if (size > 5)
                throw new InvalidDataException("RazerHid returned an invalid key assignment data length.");
            assignments[keyId] = new RazerHidButtonAssignment(
                keyId,
                arguments[offset + 1],
                arguments[offset + 2],
                arguments.Slice(offset + 4, size).ToArray());
        }
        return assignments;
    }

    internal static RazerHidButtonAssignment ParseAnalogAssignment(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 7);
        var size = arguments[6];
        if (size > 5 || arguments.Length < 7 + size)
            throw new InvalidDataException("RazerHid returned an invalid analog key assignment data length.");
        return new RazerHidButtonAssignment(
            arguments[1],
            arguments[2],
            arguments[5],
            arguments.Slice(7, size).ToArray())
        {
            ThresholdL = arguments[3],
            ThresholdH = arguments[4],
        };
    }

    internal static byte ParseObmKeymap(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 1)[0];

    internal static byte ParseActiveKeymap(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1];

}
