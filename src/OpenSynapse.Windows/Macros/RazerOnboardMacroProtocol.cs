using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Macros;

/// <summary>
/// One onboard-memory command. Class, id and payload size are the vectors declared by
/// Synapse's protocol 25 keyboard class (rzDevice25): 06:03 delete, 06:08 allocate,
/// 06:09 write, 06:80 count, 06:88 data size, 06:89 memory read, 06:8E storage info.
/// </summary>
public sealed record RazerOnboardMacroCommand(byte CommandClass, byte CommandId, byte DataSize)
{
    public byte[] CreateRequest(
        byte transactionId,
        ReadOnlySpan<byte> arguments,
        int? declaredSize = null)
    {
        var size = declaredSize ?? DataSize;
        if (size < 0 || size > DataSize || arguments.Length > size)
        {
            throw new ArgumentException(
                $"Command 0x{CommandClass:X2}:0x{CommandId:X2} accepts at most {DataSize} bytes, not {arguments.Length} arguments with declared size {size}.",
                nameof(arguments));
        }

        return RazerFeatureReport.CreateRequestWithDeclaredSize(
            transactionId,
            (byte)size,
            CommandClass,
            CommandId,
            arguments);
    }
}

/// <summary>
/// Four 16/32-bit counters from Get Macro Storage Info. MaxId counts macro slots;
/// the three memory fields are bytes.
/// </summary>
public sealed record RazerOnboardMacroStorageInfo(
    int MaxId,
    int MaxMemory,
    int AvailableMemory,
    int RecyclableMemory);

public sealed record RazerOnboardMacroMemoryChunk(int Offset, byte[] Data);

/// <summary>
/// Request and response shapes for protocol 25 keyboards, transcribed from the
/// rzDevice25 getMacroStorageInfo/getMacroMemoryData/setMacroMemoryData builders.
/// A macro id is a big-endian 16-bit value; offsets and sizes are big-endian 32-bit
/// values split into two 16-bit halves.
/// </summary>
public static class RazerOnboardMacroProtocol
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-onboard-macro").Object(
        "products", "transactionMax", "layout", "nameRecord", "items", "commands");
    private static readonly PackJson Layout = Definition["layout"].Object(
        "chunkSize", "nameStructureSize", "nameChunkSize", "allocationGranularity",
        "slotOffset", "memory", "namePage", "idPage", "storage");
    private static readonly PackJson Commands = Definition["commands"].Object(
        "delete", "allocate", "setMemory", "count", "dataSize", "memory", "storageInfo", "idList", "name", "setName");

    private static RazerOnboardMacroCommand Command(string name)
    {
        var command = HidFeatureCommand.Parse(Commands[name]);
        return new(command.Class, command.Id, command.Size);
    }

    public static readonly RazerOnboardMacroCommand DeleteMacro = Command("delete");
    public static readonly RazerOnboardMacroCommand AllocateMacroData = Command("allocate");
    public static readonly RazerOnboardMacroCommand SetMacroMemory = Command("setMemory");
    public static readonly RazerOnboardMacroCommand GetMacroCount = Command("count");
    public static readonly RazerOnboardMacroCommand GetMacroDataSize = Command("dataSize");
    public static readonly RazerOnboardMacroCommand GetMacroMemory = Command("memory");
    public static readonly RazerOnboardMacroCommand GetMacroStorageInfo = Command("storageInfo");
    public static readonly RazerOnboardMacroCommand GetMacroIdList = Command("idList");
    public static readonly RazerOnboardMacroCommand GetMacroName = Command("name");
    public static readonly RazerOnboardMacroCommand SetMacroName = Command("setName");

    public static readonly int NameStructureSize = Layout["nameStructureSize"].Integer(1, 1024);
    public static readonly int AllocationGranularity = Layout["allocationGranularity"].Integer(1, 4096);
    internal static readonly byte TransactionMax = Definition["transactionMax"].Byte();

    private static readonly int SlotOffset = Layout["slotOffset"].Integer(0, DeleteMacro.DataSize - sizeof(ushort));
    private static readonly int SlotEnd = SlotOffset + sizeof(ushort);

    private static readonly PackJson Memory = Layout["memory"].Object("offset", "length", "data");
    private static readonly int MemoryOffset = Memory["offset"].Integer(SlotEnd, Math.Min(AllocateMacroData.DataSize, GetMacroDataSize.DataSize) - sizeof(int));
    private static readonly int MemoryLengthOffset = Memory["length"].Integer(MemoryOffset + sizeof(int), GetMacroMemory.DataSize - 2);
    private static readonly int MemoryDataOffset = Memory["data"].Integer(MemoryLengthOffset + 1, Math.Min(GetMacroMemory.DataSize, SetMacroMemory.DataSize) - 1);
    public static readonly int ChunkSize = Layout["chunkSize"].Integer(1, Math.Min(GetMacroMemory.DataSize, SetMacroMemory.DataSize) - MemoryDataOffset);

    private static readonly PackJson NamePage = Layout["namePage"].Object("offset", "size", "data");
    private static readonly int NameOffset = NamePage["offset"].Integer(SlotEnd, GetMacroName.DataSize - sizeof(ushort));
    private static readonly int NameSizeOffset = NamePage["size"].Integer(NameOffset + sizeof(ushort), SetMacroName.DataSize - sizeof(ushort));
    private static readonly int NameDataOffset = NamePage["data"].Integer(NameSizeOffset + sizeof(ushort), Math.Min(GetMacroName.DataSize, SetMacroName.DataSize) - 1);
    public static readonly int NameChunkSize = Layout["nameChunkSize"].Integer(1, Math.Min(GetMacroName.DataSize, SetMacroName.DataSize) - NameDataOffset);

    private static readonly PackJson IdPage = Layout["idPage"].Object("offset", "data", "maxIds");
    private static readonly int IdPageOffset = IdPage["offset"].Integer(0, GetMacroIdList.DataSize - sizeof(ushort));
    private static readonly int IdPageDataOffset = IdPage["data"].Integer(IdPageOffset + sizeof(ushort), GetMacroIdList.DataSize - sizeof(ushort));
    internal static readonly int IdPageMaxIds = IdPage["maxIds"].Integer(1, (GetMacroIdList.DataSize - IdPageDataOffset) / sizeof(ushort));

    private static readonly PackJson Storage = Layout["storage"].Object("maxId", "maxMemory", "available", "recyclable");
    private static readonly int MaxIdOffset = Storage["maxId"].Integer(0, GetMacroStorageInfo.DataSize - sizeof(ushort));
    private static readonly int MaxMemoryOffset = Storage["maxMemory"].Integer(MaxIdOffset + sizeof(ushort), GetMacroStorageInfo.DataSize - sizeof(int));
    private static readonly int AvailableMemoryOffset = Storage["available"].Integer(MaxMemoryOffset + sizeof(int), GetMacroStorageInfo.DataSize - sizeof(int));
    private static readonly int RecyclableMemoryOffset = Storage["recyclable"].Integer(AvailableMemoryOffset + sizeof(int), GetMacroStorageInfo.DataSize - sizeof(int));

    internal static int MemoryDeclaredSize(int length) => MemoryDataOffset + length;
    internal static int IdPageDeclaredSize(int count) => IdPageDataOffset + count * sizeof(ushort);

    /// <summary>
    /// Synapse keeps 256 bytes of name/header space per macro and rounds the whole
    /// allocation up to the next 256-byte boundary.
    /// </summary>
    public static int RequiredAllocation(int macroDataSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(macroDataSize);
        return AllocationGranularity *
            (int)Math.Ceiling((macroDataSize + (double)AllocationGranularity) / AllocationGranularity);
    }

    public static byte[] CreateReadMemoryArguments(byte macroId, int offset, int length)
    {
        var arguments = new byte[MemoryDataOffset];
        WriteMemoryHeader(arguments, macroId, offset, length);
        return arguments;
    }

    public static byte[] CreateWriteMemoryArguments(
        byte macroId,
        int offset,
        ReadOnlySpan<byte> data)
    {
        if (data.Length <= 0 || data.Length > ChunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        var arguments = new byte[MemoryDeclaredSize(data.Length)];
        WriteMemoryHeader(arguments, macroId, offset, data.Length);
        data.CopyTo(arguments.AsSpan(MemoryDataOffset));
        return arguments;
    }

    private static void WriteMemoryHeader(Span<byte> arguments, byte macroId, int offset, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (length <= 0 || length > ChunkSize) throw new ArgumentOutOfRangeException(nameof(length));
        BinaryPrimitives.WriteUInt16BigEndian(arguments[SlotOffset..], macroId);
        BinaryPrimitives.WriteInt32BigEndian(arguments[MemoryOffset..], offset);
        arguments[MemoryLengthOffset] = (byte)length;
    }

    public static byte[] CreateAllocateArguments(byte macroId, int allocatedSize)
    {
        if (allocatedSize < 0 || allocatedSize % AllocationGranularity != 0)
        {
            throw new ArgumentException(
                $"Allocated macro memory must be a whole number of {AllocationGranularity}-byte blocks.",
                nameof(allocatedSize));
        }

        var arguments = new byte[AllocateMacroData.DataSize];
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(SlotOffset), macroId);
        BinaryPrimitives.WriteInt32BigEndian(arguments.AsSpan(MemoryOffset), allocatedSize);
        return arguments;
    }

    public static RazerOnboardMacroMemoryChunk ParseMemoryChunk(ReadOnlySpan<byte> response, byte? expectedMacroId = null)
    {
        var arguments = Arguments(response, MemoryDataOffset);
        RequireMacroId(arguments, expectedMacroId);
        var offset = BinaryPrimitives.ReadInt32BigEndian(arguments[MemoryOffset..]);
        var size = arguments[MemoryLengthOffset];
        if (size == 0 || size > ChunkSize || arguments.Length < MemoryDeclaredSize(size))
        {
            throw new InvalidOperationException(
                $"Onboard macro chunk declares {size} bytes but the response carries {arguments.Length - MemoryDataOffset}.");
        }

        return new RazerOnboardMacroMemoryChunk(offset, arguments.Slice(MemoryDataOffset, size).ToArray());
    }

    public static RazerOnboardMacroStorageInfo ParseStorageInfo(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, GetMacroStorageInfo.DataSize);
        return new RazerOnboardMacroStorageInfo(
            BinaryPrimitives.ReadUInt16BigEndian(data[MaxIdOffset..]),
            BinaryPrimitives.ReadInt32BigEndian(data[MaxMemoryOffset..]),
            BinaryPrimitives.ReadInt32BigEndian(data[AvailableMemoryOffset..]),
            BinaryPrimitives.ReadInt32BigEndian(data[RecyclableMemoryOffset..]));
    }


    public static int ParseMacroDataSize(ReadOnlySpan<byte> response, byte? expectedMacroId = null)
    {
        var data = Arguments(response, GetMacroDataSize.DataSize);
        RequireMacroId(data, expectedMacroId);
        return BinaryPrimitives.ReadInt32BigEndian(data[MemoryOffset..]);
    }

    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response, int minimumLength)
    {
        if (response.Length != RazerFeatureReport.Length ||
            response[RazerFeatureReport.DataSizeOffset] < minimumLength ||
            response[RazerFeatureReport.DataSizeOffset] > 80)
            throw new InvalidDataException("Onboard macro response has an invalid declared payload length.");
        return response.Slice(RazerFeatureReport.ArgumentsOffset, response[RazerFeatureReport.DataSizeOffset]);
    }

    private static void RequireMacroId(ReadOnlySpan<byte> data, byte? expectedMacroId)
    {
        if (expectedMacroId is { } id && BinaryPrimitives.ReadUInt16BigEndian(data[SlotOffset..]) != id)
            throw new InvalidDataException("Onboard macro response belongs to a different slot.");
    }

    public static byte[] CreateMacroIdArguments(byte macroId)
    {
        var arguments = new byte[SlotEnd];
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(SlotOffset), macroId);
        return arguments;
    }

    public static byte[] CreateReadNameArguments(byte macroId, int offset)
    {
        if (offset is < 0 or > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        var arguments = new byte[NameOffset + sizeof(ushort)];
        WriteNameSelector(arguments, macroId, offset);
        return arguments;
    }

    public static byte[] CreateWriteNameArguments(
        byte macroId,
        int offset,
        ReadOnlySpan<byte> data)
    {
        if (offset is < 0 or > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        if (data.Length <= 0 || data.Length > NameChunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        var arguments = new byte[NameDataOffset + data.Length];
        WriteNameSelector(arguments, macroId, offset);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(NameSizeOffset), (ushort)NameStructureSize);
        data.CopyTo(arguments.AsSpan(NameDataOffset));
        return arguments;
    }

    private static void WriteNameSelector(Span<byte> arguments, byte macroId, int offset)
    {
        BinaryPrimitives.WriteUInt16BigEndian(arguments[SlotOffset..], macroId);
        BinaryPrimitives.WriteUInt16BigEndian(arguments[NameOffset..], (ushort)offset);
    }

    public static byte[] ParseNameChunk(
        ReadOnlySpan<byte> response,
        byte expectedMacroId,
        int expectedOffset,
        int expectedLength)
    {
        var arguments = Arguments(response, 0);
        if (expectedLength <= 0 || expectedLength > NameChunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedLength));
        }

        // Firmware variants either return the payload alone or repeat the id/offset
        // header in front of it. Both shapes are accepted, but a mismatched header is
        // not silently treated as data.
        if (arguments.Length >= NameDataOffset + expectedLength)
        {
            RequireMacroId(arguments, expectedMacroId);
            if (BinaryPrimitives.ReadUInt16BigEndian(arguments[NameOffset..]) != expectedOffset)
                throw new InvalidDataException("Onboard macro name response belongs to a different offset.");
            return arguments.Slice(NameDataOffset, expectedLength).ToArray();
        }

        if (arguments.Length < expectedLength)
        {
            throw new InvalidDataException(
                $"Onboard macro name chunk returned {arguments.Length} bytes, expected {expectedLength}.");
        }

        return arguments.Slice(0, expectedLength).ToArray();
    }

    public static byte[] CreateMacroIdListArguments(int offset)
    {
        if (offset is < 0 or > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        var arguments = new byte[IdPageOffset + sizeof(ushort)];
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(IdPageOffset), (ushort)offset);
        return arguments;
    }

    /// <summary>
    /// Macro count is read independently. Each ID page echoes its offset, carries a
    /// firmware size field, then the caller-requested IDs as big-endian 16-bit values.
    /// </summary>
    public static int ParseMacroCount(ReadOnlySpan<byte> response)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(response.Length, RazerFeatureReport.ArgumentsOffset + sizeof(ushort));
        if (response[RazerFeatureReport.DataSizeOffset] != sizeof(ushort))
        {
            throw new InvalidOperationException(
                $"Onboard macro count declares {response[RazerFeatureReport.DataSizeOffset]} bytes, expected 2.");
        }
        return BinaryPrimitives.ReadUInt16BigEndian(response[RazerFeatureReport.ArgumentsOffset..]);
    }

    public static byte[] ParseMacroIdList(
        ReadOnlySpan<byte> response,
        int expectedOffset,
        int expectedCount)
    {
        if (expectedOffset is < 0 or > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedOffset));
        }
        if (expectedCount < 0 || expectedCount > IdPageMaxIds)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedCount));
        }

        var declaredLength = IdPageDeclaredSize(expectedCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(response.Length, RazerFeatureReport.ArgumentsOffset + declaredLength);
        if (response[RazerFeatureReport.DataSizeOffset] != declaredLength)
        {
            throw new InvalidOperationException(
                $"Onboard macro id page declares {response[RazerFeatureReport.DataSizeOffset]} bytes, expected {declaredLength}.");
        }

        var data = response.Slice(RazerFeatureReport.ArgumentsOffset, declaredLength);
        var returnedOffset = BinaryPrimitives.ReadUInt16BigEndian(data[IdPageOffset..]);
        if (returnedOffset != expectedOffset)
        {
            throw new InvalidOperationException(
                $"Onboard macro id page returned offset {returnedOffset}, expected {expectedOffset}.");
        }

        var ids = new byte[expectedCount];
        for (var index = 0; index < expectedCount; index++)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(data[(IdPageDataOffset + index * sizeof(ushort))..]);
            if (id is <= 0 or > byte.MaxValue)
            {
                throw new InvalidOperationException($"Onboard macro id {id} does not fit a byte slot.");
            }

            ids[index] = (byte)id;
        }

        return ids;
    }
}

