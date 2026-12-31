using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// P2 is a compact packet wrapped in the RzUdd envelope, not a P1 class/id frame.
internal static class RazerHidP2Protocol
{
    private static readonly HidPacketEnvelope Envelope = new(TrustedHidData.Load("razer-p2"));
    private static readonly HidPacketEnvelope.Command ActiveProfile = Envelope.Bind("active-profile"),
        ProfileData = Envelope.Bind("profile-data"), ProfileName = Envelope.Bind("profile-name"),
        CallbackState = Envelope.Bind("callback-state");

    internal static int TransportLength => Envelope.Length;
    internal static int ProfileDataLength => ProfileData.Size;
    internal static byte[] CreateReadActiveProfilePacket() => Envelope.ReadPacket(ActiveProfile);
    internal static byte[] CreateReadProfileDataPacket(byte profileId) => Envelope.ReadPacket(ProfileData, [profileId]);
    internal static byte[] CreateReadProfileNamePacket(byte profileId) => Envelope.ReadPacket(ProfileName, [profileId]);
    internal static byte[] CreateReadCallbackStatePacket() => Envelope.ReadPacket(CallbackState);
    internal static byte[] CreateTransportFrame(ReadOnlySpan<byte> packet) => Envelope.EncodeRead(packet);
    internal static byte[] ParseTransportFrame(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> requestPacket) =>
        Envelope.DecodeRead(frame, requestPacket);

    // Only the legacy hardware owner can call this after validating the snapshot.
    internal static byte[] CreateLegacyWriteFrame(ReadOnlySpan<byte> profile) => Envelope.EncodeWrite(ProfileData, profile);
    internal static byte[] ParseLegacyReply(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> request) => Envelope.DecodeReply(frame, request);

    internal static byte[] ParseActiveProfile(ReadOnlySpan<byte> response) => Envelope.ReadPayload(response, ActiveProfile).ToArray();
    internal static byte[] ParseProfileData(ReadOnlySpan<byte> response) => Envelope.ReadPayload(response, ProfileData).ToArray();
    internal static byte[] ParseProfileName(ReadOnlySpan<byte> response) => Envelope.ReadPayload(response, ProfileName)[1..].ToArray();
    internal static bool ParseCallbackState(ReadOnlySpan<byte> response) => Envelope.ReadPayload(response, CallbackState)[0] != 0;
}
