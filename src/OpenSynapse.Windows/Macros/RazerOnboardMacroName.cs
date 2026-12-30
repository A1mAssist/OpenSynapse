using System.Buffers.Binary;
using System.Text;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Macros;

/// <summary>
/// The 250-byte name block that protocol 25 stores next to a macro. The macro data
/// stream is a separate allocation; this block carries the user identity used by the
/// middleware to match a local macro GUID to a device slot.
/// </summary>
public sealed record RazerOnboardMacroName(
    Guid Guid,
    int NumItems,
    string Name,
    byte[] ExtraInfo,
    string Timestamp,
    string Hash)
{
    public static readonly int DeviceSize = RazerOnboardMacroProtocol.NameStructureSize;
    private static readonly PackJson Layout = RazerOnboardMacroProtocol.Definition["nameRecord"].Object(
        "guidOffset", "itemCountOffset", "itemCountMaximum", "name", "extra", "timestamp", "hash");
    private static readonly int GuidOffset = Layout["guidOffset"].Integer(0, DeviceSize - 16);
    private static readonly int NumItemsOffset = Layout["itemCountOffset"].Integer(GuidOffset + 16, DeviceSize - sizeof(int));
    private static readonly int NumItemsMaximum = Layout["itemCountMaximum"].Integer(0, int.MaxValue);
    private static readonly (int Offset, int Length) NameField = ReadField("name", NumItemsOffset + sizeof(int));
    private static readonly (int Offset, int Length) ExtraField = ReadField("extra", NameField.Offset + NameField.Length);
    private static readonly (int Offset, int Length) TimestampField = ReadField("timestamp", ExtraField.Offset + ExtraField.Length);
    private static readonly (int Offset, int Length) HashField = ReadField("hash", TimestampField.Offset + TimestampField.Length);
    public static readonly int NameLength = NameField.Length;
    public static readonly int ExtraInfoLength = ExtraField.Length;
    public static readonly int TimestampLength = TimestampField.Length;
    public static readonly int HashLength = HashField.Length;

    private static readonly UTF8Encoding Utf8 = new(false, false);

    public static RazerOnboardMacroName Empty { get; } = new(
        Guid.Empty, 0, string.Empty, [], string.Empty, string.Empty);

    public static RazerOnboardMacroName Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < DeviceSize)
        {
            throw new InvalidDataException(
                $"Onboard macro name block carries {data.Length} bytes, expected at least {DeviceSize}.");
        }

        var numItems = BinaryPrimitives.ReadInt32LittleEndian(data[NumItemsOffset..]);
        if (numItems < 0)
        {
            throw new InvalidDataException("Onboard macro name block declares a negative item count.");
        }

        return new(
            new Guid(data.Slice(GuidOffset, 16)),
            numItems,
            ReadText(data.Slice(NameField.Offset, NameLength)),
            data.Slice(ExtraField.Offset, ExtraInfoLength).ToArray(),
            ReadText(data.Slice(TimestampField.Offset, TimestampLength)),
            ReadText(data.Slice(HashField.Offset, HashLength)));
    }

    public byte[] Encode()
    {
        var data = new byte[DeviceSize];
        Guid.TryWriteBytes(data.AsSpan(GuidOffset, 16));
        BinaryPrimitives.WriteInt32LittleEndian(
            data.AsSpan(NumItemsOffset),
            Math.Clamp(NumItems, 0, NumItemsMaximum));
        WriteText(data.AsSpan(NameField.Offset, NameLength), Name);
        var extra = ExtraInfo ?? [];
        extra.AsSpan(0, Math.Min(extra.Length, ExtraInfoLength))
            .CopyTo(data.AsSpan(ExtraField.Offset, ExtraInfoLength));
        WriteText(data.AsSpan(TimestampField.Offset, TimestampLength), Timestamp);
        WriteText(data.AsSpan(HashField.Offset, HashLength), Hash);
        return data;
    }

    private static (int Offset, int Length) ReadField(string name, int minimumOffset)
    {
        var field = Layout[name].Object("offset", "length");
        var offset = field["offset"].Integer(minimumOffset, DeviceSize - 1);
        return (offset, field["length"].Integer(1, DeviceSize - offset));
    }

    private static string ReadText(ReadOnlySpan<byte> data)
    {
        var terminator = data.IndexOf((byte)0);
        return Utf8.GetString(terminator >= 0 ? data[..terminator] : data);
    }

    private static void WriteText(Span<byte> destination, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var encoded = Utf8.GetBytes(value);
        var length = Math.Min(encoded.Length, destination.Length);
        while (length > 0 && length < encoded.Length && (encoded[length] & 0xC0) == 0x80)
        {
            length--;
        }

        encoded.AsSpan(0, length).CopyTo(destination);
    }
}
