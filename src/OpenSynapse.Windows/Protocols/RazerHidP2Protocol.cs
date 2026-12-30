using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// P2 is a compact packet wrapped in the RzUdd envelope, not a P1 class/id frame.
internal static class RazerHidP2Protocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-p2");
    private static readonly HidPacketEnvelope Envelope = new(Definition["frame"]);
    private static readonly byte ReadFlag = Definition["readFlag"].Byte();
    private static readonly byte WriteFlag = Definition["writeFlag"].Byte();
    private static readonly int ReadStatusOffset = Definition["readReply"]["statusOffset"].Integer(1, Envelope.Length - 1);
    private static readonly byte[] ReadStatuses = Definition["readReply"]["statuses"].Array(1, 256).Select(x => x.Byte()).ToArray();
    private static readonly int LegacyVersionOffset = Definition["legacyReply"]["versionOffset"].Integer(1, Envelope.Length - 1);
    private static readonly int LegacyStatusOffset = Definition["legacyReply"]["statusOffset"].Integer(1, Envelope.Length - 1);
    private static readonly byte LegacyVersion = Definition["legacyReply"]["version"].Byte();
    private static readonly byte LegacyStatus = Definition["legacyReply"]["status"].Byte();
    private static readonly (byte Id, int Size) ActiveProfile = Command("active-profile");
    private static readonly (byte Id, int Size) ProfileData = Command("profile-data");
    private static readonly (byte Id, int Size) ProfileName = Command("profile-name");
    private static readonly (byte Id, int Size) CallbackState = Command("callback-state");

    internal static int TransportLength => Envelope.Length;
    internal static int ProfileDataLength => ProfileData.Size;
    internal static byte[] CreateReadActiveProfilePacket() => CreatePacket(ActiveProfile, ReadFlag);
    internal static byte[] CreateReadProfileDataPacket(byte profileId) => CreatePacket(ProfileData, ReadFlag, [profileId]);
    internal static byte[] CreateReadProfileNamePacket(byte profileId) => CreatePacket(ProfileName, ReadFlag, [profileId]);
    internal static byte[] CreateReadCallbackStatePacket() => CreatePacket(CallbackState, ReadFlag);

    internal static byte[] CreateTransportFrame(ReadOnlySpan<byte> packet)
    {
        ValidateReadPacket(packet);
        return Envelope.Encode(packet);
    }

    internal static byte[] ParseTransportFrame(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> requestPacket)
    {
        ValidateReadPacket(requestPacket);
        if (frame.Length != TransportLength || !ReadStatuses.AsSpan().Contains(frame[ReadStatusOffset]))
            throw new InvalidDataException("The P2 transport response status is invalid.");
        return Envelope.Decode(frame, requestPacket, allowAlternateChecksum: true);
    }

    // Only the legacy hardware owner can call this after validating the snapshot.
    internal static byte[] CreateLegacyWriteFrame(ReadOnlySpan<byte> profile) =>
        Envelope.Encode(CreatePacket(ProfileData, WriteFlag, profile));

    internal static byte[] ParseLegacyReply(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> request)
    {
        if (frame.Length != TransportLength || frame[LegacyVersionOffset] != LegacyVersion || frame[LegacyStatusOffset] != LegacyStatus)
            throw new InvalidDataException("The P2 hardware response version or status is invalid.");
        return Envelope.DecodeReply(frame, request);
    }

    internal static byte[] ParseActiveProfile(ReadOnlySpan<byte> response) => ReadPayload(response, ActiveProfile).ToArray();
    internal static byte[] ParseProfileData(ReadOnlySpan<byte> response) => ReadPayload(response, ProfileData).ToArray();
    internal static byte[] ParseProfileName(ReadOnlySpan<byte> response) => ReadPayload(response, ProfileName)[1..].ToArray();
    internal static bool ParseCallbackState(ReadOnlySpan<byte> response) => ReadPayload(response, CallbackState)[0] != 0;

    private static (byte Id, int Size) Command(string name)
    {
        var command = Definition["commands"][name].Object("id", "size");
        return (command["id"].Byte(), command["size"].Integer(1, Envelope.Capacity));
    }

    private static byte[] CreatePacket((byte Id, int Size) command, byte flag, ReadOnlySpan<byte> payload = default)
    {
        var packet = new byte[Envelope.PacketHeaderLength + command.Size];
        packet[0] = command.Id;
        packet[1] = (byte)command.Size;
        packet[2] = flag;
        payload.CopyTo(packet.AsSpan(Envelope.PacketHeaderLength));
        return packet;
    }

    private static void ValidateReadPacket(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < Envelope.PacketHeaderLength || packet[1] != packet.Length - Envelope.PacketHeaderLength || packet[2] != ReadFlag)
            throw new ArgumentException("The P2 packet must be a read with a payload length matching its buffer.", nameof(packet));
    }

    private static ReadOnlySpan<byte> ReadPayload(ReadOnlySpan<byte> response, (byte Id, int Size) command)
    {
        if (response.Length != Envelope.PacketHeaderLength + command.Size ||
            response[0] != command.Id || response[1] != command.Size || response[2] != ReadFlag)
            throw new InvalidDataException("The P2 response header or length is invalid.");
        return response[Envelope.PacketHeaderLength..];
    }
}
