using OpenSynapse.Windows.Devices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.DevicePacks;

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
    internal const byte ProfileId = 0x01;
    internal const byte NormalMode = 0x00;
    internal const byte HypershiftMode = 0x01;
    private static readonly PackJson Definition = TrustedHidData.Load("razer-mapping");
    private static readonly byte TransactionId = Definition["transaction"].Byte();
    internal static readonly HidAssignmentLayout Assignment = new(Definition["assignment"]);
    private static readonly HidAssignmentLayout Analog = new(Definition["analog"], analog: true);
    private static readonly PackJson ButtonReadback = Definition["buttonReadback"].Object("mediaBytes", "hyperShiftValue");
    private static readonly int MediaBytes = ButtonReadback["mediaBytes"].Integer(2, Assignment.MaxData);
    private static readonly byte HyperShiftValue = (byte)ButtonReadback["hyperShiftValue"].Integer(1, byte.MaxValue);
    internal static readonly int MaxBatch = Definition["maxBatch"].Integer(1, 79 / Assignment.Stride);
    private static readonly HidFeatureCommand ButtonList = Command("getButtonList"),
        KeyList = Command("getKeyAssignmentList"), GetButton = Command("getAssignment"), SetButton = Command("setAssignment"),
        GetKey = Command("getKeyAssignment"), SetKey = Command("setKeyAssignment"), GetAnalog = Command("getAnalogKeyAssignment"),
        SetAnalog = Command("setAnalogKeyAssignment"), ActiveKeymap = Command("getActiveKeymap"),
        GetObm = Command("getObmKeymap"), SetObm = Command("setObmKeymap");
    internal static readonly HidFeatureCommand GetMultiKey = Command("getMultiKeyAssignment"),
        SetMultiKey = Command("setMultiKeyAssignment");

    internal static RazerHidRequest GetButtonList() => Create("getButtonList", ButtonList, []);

    /// <summary>
    /// Keyboards list their key table with 0x8F. The 0x84 button list also carries
    /// modifier buttons that 0x8D rejects, so it cannot drive keyboard rows.
    /// </summary>
    internal static RazerHidRequest GetKeyAssignmentList(byte profileId, byte mode) =>
        Create("getKeyAssignmentList", KeyList, [profileId, mode, 0]);

    internal static RazerHidRequest GetAssignment(byte profileId, byte buttonId, byte mode) =>
        ReadAssignment("getAssignment", GetButton, Assignment, profileId, buttonId, mode);

    /// <summary>Keyboards read and write the key table (0x8D/0x0D), not the button table.</summary>
    internal static RazerHidRequest GetKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte? dataSize = null) => ReadAssignment("getKeyAssignment", GetKey, Assignment, profileId, keyId, mode, dataSize);

    /// <summary>
    /// Huntsman V3 Pro firmware rejects 0x8D for modifier and navigation keys. Synapse
    /// reads every key through the multi-key table instead, one nine-byte slot per key.
    /// </summary>
    internal static RazerHidRequest GetMultiKeyAssignment(byte profileId, byte keyId, byte mode) =>
        ReadMultiKey("getMultiKeyAssignment", profileId, [keyId], mode);

    /// <summary>
    /// Synapse reads the multi-key table in batches of eight {keyId, mode} slots,
    /// declaring 1 + 9 * count bytes. One request instead of eight keeps the HID
    /// channel free enough for software lighting while the page loads.
    /// </summary>
    internal static RazerHidRequest GetMultiKeyAssignments(
        byte profileId,
        IReadOnlyList<byte> keyIds,
        byte mode) => ReadMultiKey("getMultiKeyAssignments", profileId, keyIds, mode);

    private static RazerHidRequest ReadMultiKey(string name, byte profileId, IReadOnlyList<byte> keyIds, byte mode)
    {
        if (keyIds.Count == 0 || keyIds.Count > MaxBatch)
            throw new ArgumentOutOfRangeException(nameof(keyIds));
        var arguments = new byte[1 + Assignment.Stride * keyIds.Count];
        arguments[0] = profileId;
        for (var index = 0; index < keyIds.Count; index++)
            Assignment.WriteSelector(arguments.AsSpan(1 + Assignment.Stride * index), keyIds[index], mode);
        return Create(name, GetMultiKey, arguments, (byte)arguments.Length);
    }

    internal static RazerHidRequest GetAnalogKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte? dataSize = null) => ReadAssignment("getAnalogKeyAssignment", GetAnalog, Analog, profileId, keyId, mode, dataSize);

    /// <summary>02EB selects its active keymap before accessing the assignment table.</summary>
    internal static RazerHidRequest GetActiveKeymap(byte profileId) =>
        Create("getActiveKeymap", ActiveKeymap, [profileId, 0]);

    /// <summary>
    /// Synapse selects an OBM keymap before it reads any assignment table.
    /// The keypad engine rejects reads with 0x05 while the target keymap is unset.
    /// </summary>
    internal static RazerHidRequest GetObmKeymap() => Create("getObmKeymap", GetObm, []);

    internal static RazerHidRequest SetObmKeymap(byte keymapId) => Create("setObmKeymap", SetObm, [keymapId]);

    internal static RazerHidRequest SetAssignment(
        byte profileId,
        byte buttonId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data) => WriteAssignment("setAssignment", SetButton, profileId, buttonId, mode, functionId, data);

    internal static RazerHidRequest SetKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data,
        byte? dataSize = null) => WriteAssignment("setKeyAssignment", SetKey, profileId, keyId, mode, functionId, data, dataSize);

    internal static RazerHidRequest SetAnalogKeyAssignment(
        byte profileId,
        byte keyId,
        byte mode,
        byte thresholdL,
        byte thresholdH,
        byte functionId,
        ReadOnlySpan<byte> data,
        byte? dataSize = null)
    {
        if (data.Length > Analog.MaxData) throw new ArgumentOutOfRangeException(nameof(data));
        Span<byte> arguments = stackalloc byte[1 + Analog.Data + data.Length];
        arguments.Clear();
        arguments[0] = profileId;
        var slot = arguments[1..];
        Analog.Write(slot, keyId, mode, functionId, (byte)data.Length, data);
        slot[Analog.ThresholdL] = thresholdL;
        slot[Analog.ThresholdH] = thresholdH;
        return Create("setAnalogKeyAssignment", SetAnalog, arguments, Math.Max(dataSize ?? SetAnalog.Size, (byte)arguments.Length));
    }

    private static RazerHidRequest WriteAssignment(string name, HidFeatureCommand command, byte profileId,
        byte id, byte mode, byte functionId, ReadOnlySpan<byte> data, byte? dataSize = null)
    {
        if (data.Length > Assignment.MaxData) throw new ArgumentOutOfRangeException(nameof(data));
        Span<byte> arguments = stackalloc byte[1 + Assignment.Data + data.Length];
        arguments.Clear();
        arguments[0] = profileId;
        Assignment.Write(arguments[1..], id, mode, functionId, (byte)data.Length, data);
        return Create(name, command, arguments, dataSize);
    }

    private static RazerHidRequest ReadAssignment(string name, HidFeatureCommand command, HidAssignmentLayout layout,
        byte profileId, byte id, byte mode, byte? dataSize = null)
    {
        Span<byte> arguments = stackalloc byte[2 + Math.Max(layout.Id, layout.Mode)];
        arguments.Clear();
        arguments[0] = profileId;
        layout.WriteSelector(arguments[1..], id, mode);
        return Create(name, command, arguments, dataSize);
    }

    private static HidFeatureCommand Command(string name) => HidFeatureCommand.Parse(Definition["commands"][name]);

    private static RazerHidRequest Create(string name, HidFeatureCommand command, ReadOnlySpan<byte> arguments, byte? size = null) =>
        new("mapping." + name, RazerFeatureReport.CreateRequest(TransactionId, size ?? command.Size, command.Class, command.Id, arguments));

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
        var slot = RazerHidStandardProtocol.Arguments(response, (byte)(1 + Assignment.Data))[1..];
        var buttonTable = response[RazerFeatureReport.CommandIdOffset] == GetButton.Id;
        var size = (int)slot[Assignment.Size];
        var action = slot[Assignment.Action];
        if (size == 1 && slot.Length > Assignment.Data)
        {
            // Some mouse firmware reports size 1 for fixed-width actions; Synapse reads their full data fields.
            size = action switch
            {
                RazerHidMappingFunctions.KeyCode => 2,
                RazerHidMappingFunctions.MediaKeys when buttonTable => MediaBytes,
                RazerHidMappingFunctions.TurboModeKey => 4,
                RazerHidMappingFunctions.TurboModeButton => 3,
                RazerHidMappingFunctions.Dpi when slot[Assignment.Data] == 5 => 5,
                _ => size,
            };
        }
        var data = Assignment.ReadData(slot, size);
        // Synapse decodes Off without consuming its fixed-width data field.
        // Firmware may count zero padding as data; keep canonical Off empty
        // without accepting nonzero bytes as a valid disabled assignment.
        if (action == RazerHidMappingFunctions.Off && data.All(static value => value == 0))
            data = [];
        return new RazerHidButtonAssignment(slot[Assignment.Id], slot[Assignment.Mode], action,
            buttonTable ? NormalizeButtonData(action, data) : data);
    }

    // Firmware can echo zero for HyperShift. Never turn an Off assignment into a modifier.
    internal static byte[] NormalizeButtonData(byte functionId, byte[] data) =>
        functionId == RazerHidMappingFunctions.ModeButtonkey && data is [0] ? [HyperShiftValue] : data;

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
        var arguments = RazerHidStandardProtocol.Arguments(response, (byte)(1 + Assignment.Stride));
        var requested = keyIds.ToHashSet();
        var assignments = new Dictionary<byte, RazerHidButtonAssignment>(keyIds.Count);
        for (var offset = 1; offset + Assignment.Stride <= arguments.Length; offset += Assignment.Stride)
        {
            var slot = arguments.Slice(offset, Assignment.Stride);
            var keyId = slot[Assignment.Id];
            if (slot[Assignment.Mode] != mode || !requested.Contains(keyId))
                continue;
            assignments[keyId] = new RazerHidButtonAssignment(
                keyId, mode, slot[Assignment.Action], Assignment.ReadData(slot, slot[Assignment.Size]));
        }
        return assignments;
    }

    internal static RazerHidButtonAssignment ParseAnalogAssignment(ReadOnlySpan<byte> response)
    {
        var slot = RazerHidStandardProtocol.Arguments(response, (byte)(1 + Analog.Data))[1..];
        return new RazerHidButtonAssignment(
            slot[Analog.Id], slot[Analog.Mode], slot[Analog.Action], Analog.ReadData(slot, slot[Analog.Size]))
        {
            ThresholdL = slot[Analog.ThresholdL],
            ThresholdH = slot[Analog.ThresholdH],
        };
    }

    internal static byte ParseObmKeymap(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 1)[0];

    internal static byte ParseActiveKeymap(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1];

}
