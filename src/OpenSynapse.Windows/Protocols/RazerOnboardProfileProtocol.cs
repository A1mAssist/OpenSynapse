using System.Buffers.Binary;
using System.Text;
using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>One onboard profile slot with its stored color.</summary>
public readonly record struct RazerProfileColor(
    byte ProfileId,
    byte Red,
    byte Green,
    byte Blue);

/// <summary>
/// Class 0x05 onboard profile commands from the shared Razer middleware profile table.
/// The 0099 Basilisk V3 and 00B6 DeathAdder V3 Pro bundles both register the same tuples:
/// get max profiles supported [1,5,138], get number of profiles [1,5,128],
/// get profile id list [80,5,129],
/// create new profile [1,5,2], delete profile [1,5,3], set profile reset [1,5,11],
/// set active profile ID [1,5,4], get active profile ID [1,5,132],
/// set profile color [4,5,12], get profile color [4,5,140] and read profile name
/// [80,5,136] as 64-byte chunks of the 250-byte GUID/name structure.
/// The first tuple byte is the declared data size; the payload follows the command header.
/// </summary>
public static class RazerOnboardProfileProtocol
{
    private static readonly PackJson NameSpec = Wire.Definition["profileName"].Object("length", "guidLength", "textLength", "chunkSize");
    private static readonly int ProfileNameGuidSize = NameSpec["guidLength"].Integer(16, 16);
    private static readonly int ProfileNameTextSize = NameSpec["textLength"].Integer(1, ProfileNameStructureLength - ProfileNameGuidSize);
    private static readonly byte ProfileNameHeaderSize = Wire.Name.Length;
    // Also exposed as a compile-time byte-sized length in callers constructing profile fixtures.
    public const int ProfileNameStructureLength = 250;
    public static int ProfileNameChunkSize { get; } = NameSpec["chunkSize"].Integer(1,
        Math.Min(Wire.Profiles["GetProfileName"].Size, Wire.Profiles["SetProfileName"].Size) - ProfileNameHeaderSize);

    static RazerOnboardProfileProtocol() => NameSpec["length"].Integer(ProfileNameStructureLength, ProfileNameStructureLength);

    public static byte[] CreateAltGetMaxProfilesSupportedRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "AltGetMaxProfilesSupported");

    public static byte[] CreateAltGetNumberOfProfilesRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "AltGetNumberOfProfiles");

    public static byte[] CreateAltCreateNewProfileRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "AltCreateNewProfile", Wire.Single.Payload(profileId));

    public static byte[] CreateAltDeleteProfileRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "AltDeleteProfile", Wire.Single.Payload(profileId));

    public static byte[] CreateAltSetActiveProfileIdRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "AltSetActiveProfileId", Wire.Single.Payload(profileId));

    public static byte[] CreateAltGetActiveProfileIdRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "AltGetActiveProfileId");

    public static byte[] CreateGetMaxProfilesSupportedRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "GetMaxProfilesSupported");

    public static byte[] CreateGetNumberOfProfilesRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "GetNumberOfProfiles");

    public static byte[] CreateGetProfileIdsRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "GetProfileIds");

    public static byte[] CreateNewProfileRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "CreateNewProfile", Wire.Single.Payload(profileId));

    public static byte[] CreateDeleteProfileRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "DeleteProfile", Wire.Single.Payload(profileId));

    public static byte[] CreateSetProfileResetRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "SetProfileReset", Wire.Single.Payload(profileId));

    public static byte[] CreateSetActiveProfileIdRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "SetActiveProfileId", Wire.Single.Payload(profileId));

    public static byte[] CreateGetActiveProfileIdRequest(byte transactionId) =>
        Wire.Profiles.Request(transactionId, "GetActiveProfileId");

    public static byte[] CreateSetProfileColorRequest(byte transactionId, byte profileId, byte red, byte green, byte blue) =>
        Wire.Profiles.Request(transactionId, "SetProfileColor", Wire.Color.Payload(profileId, red, green, blue));

    public static byte[] CreateGetProfileColorRequest(byte transactionId, byte profileId) =>
        Wire.Profiles.Request(transactionId, "GetProfileColor", Wire.Color.Payload(profileId));

    public static byte[] CreateGetProfileNameRequest(
        byte transactionId,
        byte profileId,
        int offset,
        int chunkSize)
    {
        if (offset is < 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if (chunkSize < 0 || chunkSize > Wire.Profiles["GetProfileName"].Size - ProfileNameHeaderSize)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }

        // rzDevice25 sends the chunk size plus the five-byte reply header as the
        // declared report length, while the read request's size field stays zero.
        var arguments = Wire.Name.Payload(profileId);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Name[1]), (ushort)offset);
        return Wire.Profiles.Request(transactionId, "GetProfileName", arguments, chunkSize + ProfileNameHeaderSize);
    }

    /// <summary>
    /// Writes one chunk of the 250-byte GUID/name/owner/hash structure. The middleware
    /// pads its staging buffer to 80 bytes but declares only the five-byte header plus
    /// the chunk on the wire, so the last chunk declares 63 bytes rather than 80.
    /// </summary>
    public static byte[] CreateSetProfileNameRequest(
        byte transactionId,
        byte profileId,
        int offset,
        int totalLength,
        ReadOnlySpan<byte> chunk)
    {
        if (totalLength is < 1 or > ProfileNameStructureLength)
        {
            throw new ArgumentOutOfRangeException(nameof(totalLength));
        }
        if (offset < 0 || offset > totalLength)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if (chunk.Length < 1 || chunk.Length > ProfileNameChunkSize || chunk.Length > totalLength - offset)
        {
            throw new ArgumentOutOfRangeException(nameof(chunk));
        }

        var arguments = new byte[ProfileNameHeaderSize + chunk.Length];
        arguments[Wire.Name[0]] = profileId;
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Name[1]), (ushort)offset);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Name[2]), (ushort)totalLength);
        chunk.CopyTo(arguments.AsSpan(ProfileNameHeaderSize));
        return Wire.Profiles.Request(transactionId, "SetProfileName", arguments, arguments.Length);
    }

    public static byte ParseNumberOfProfiles(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Arguments(response, request, Wire.Single.Length, "Number of profiles")[Wire.Single[0]];

    public static byte ParseMaxProfilesSupported(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Arguments(response, request, Wire.Single.Length, "Maximum profile count")[Wire.Single[0]];

    public static byte ParseProfileId(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Arguments(response, request, Wire.Single.Length, "Profile id")[Wire.Single[0]];

    public static byte[] ParseProfileNameChunk(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte profileId,
        int offset)
    {
        var arguments = Arguments(response, request, ProfileNameHeaderSize, "Profile name");
        var payload = arguments[..response[RazerFeatureReport.DataSizeOffset]];
        if (payload[Wire.Name[0]] != profileId || BinaryPrimitives.ReadUInt16BigEndian(payload[Wire.Name[1]..]) != offset)
        {
            throw new InvalidOperationException(
                "Profile name reply does not match the requested profile or offset.");
        }

        return payload[ProfileNameHeaderSize..].ToArray();
    }

    /// <summary>
    /// GUIDs are kept in firmware byte order end to end. The value is only used as an
    /// opaque identity, so no text/endianness conversion is applied.
    /// </summary>
    public static Guid DecodeProfileGuid(ReadOnlySpan<byte> structure)
    {
        if (structure.Length < ProfileNameGuidSize)
        {
            throw new InvalidOperationException("Profile name structure is shorter than its GUID.");
        }

        return new Guid(structure[..ProfileNameGuidSize]);
    }

    public static byte[] CreateProfilePointerStructure(Guid profileGuid)
    {
        var structure = new byte[ProfileNameStructureLength];
        if (!profileGuid.TryWriteBytes(structure))
        {
            throw new InvalidOperationException("The profile GUID could not be encoded.");
        }

        return structure;
    }

    public static string DecodeProfileName(ReadOnlySpan<byte> structure)
    {
        if (structure.Length < ProfileNameGuidSize + ProfileNameTextSize)
        {
            return string.Empty;
        }

        var name = structure.Slice(ProfileNameGuidSize, ProfileNameTextSize);
        var end = name.IndexOf((byte)0);
        if (end >= 0)
        {
            name = name[..end];
        }

        return Encoding.UTF8.GetString(name);
    }

    /// <summary>
    /// Parses [count, id...] from the 0x81 response. rzDevice25 takes data[0] as the
    /// count and slices the ids that follow; the fixed 80-byte reply buffer can carry
    /// residual bytes after them, and Razer never inspects that tail.
    /// </summary>
    public static byte[] ParseProfileIds(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        // The reply only carries count + ids, so its declared size is shorter than the
        // 80-byte receive buffer the request asks for. The transport already matched the
        // report id, transaction, command and checksum; re-checking the checksum here
        // rejected the 7-byte reply some firmware sends, because its CRC covers only the
        // bytes it actually filled.
        if (response.Length != RazerFeatureReport.Length ||
            request.Length != RazerFeatureReport.Length ||
            response[RazerFeatureReport.DataSizeOffset] < Wire.Single.Length ||
            response[RazerFeatureReport.DataSizeOffset] > Wire.Profiles["GetProfileIds"].Size ||
            !RazerFeatureReport.IsAcceptedStatus(response[1]) ||
            response[RazerFeatureReport.CommandClassOffset] != request[RazerFeatureReport.CommandClassOffset] ||
            response[RazerFeatureReport.CommandIdOffset] != request[RazerFeatureReport.CommandIdOffset])
        {
            throw new InvalidOperationException(
                "Profile id list returned an invalid or out-of-order feature report.");
        }

        var payload = response.Slice(RazerFeatureReport.ArgumentsOffset, response[RazerFeatureReport.DataSizeOffset]);
        return payload.Slice(Wire.Single.Length, Math.Min(payload[Wire.Single[0]], payload.Length - Wire.Single.Length)).ToArray();
    }

    public static RazerProfileColor ParseProfileColor(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Color.Length, "Profile color");
        return new(arguments[Wire.Color[0]], arguments[Wire.Color[1]], arguments[Wire.Color[2]], arguments[Wire.Color[3]]);
    }

    private static ReadOnlySpan<byte> Arguments(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments))
        {
            throw new InvalidOperationException(
                $"{feature} returned an invalid or out-of-order feature report.");
        }

        return response[RazerFeatureReport.ArgumentsOffset..];
    }
}
