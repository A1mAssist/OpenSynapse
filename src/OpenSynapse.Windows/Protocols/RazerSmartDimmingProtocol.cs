using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerSmartDimmingMode : byte
{
    Half = 0,
    Quarter = 1,
    Off = 2,
}

public readonly record struct RazerSmartDimmingState(
    byte ProfileId,
    byte Status,
    RazerSmartDimmingMode Mode);

/// <summary>
/// Protocol 25 class 0x07 smart illumination control from the Basilisk V3 Pro 35K
/// bundle (00CC/7846). Reads use 07:93 with a profile byte; writes use 07:13 with
/// [profile, enabled, mode]. The bundle maps UI values 0/25/50 to Off/Quarter/Half.
/// </summary>
public static class RazerSmartDimmingProtocol
{
    public static byte CommandClass => Read.Class;
    public static byte GetCommandId => Read.Id;
    public static byte SetCommandId => Write.Id;
    public static byte FrameArguments => Read.Size;

    private static readonly PackJson Layout = RazerAccessoryWire.Data["dimming"].Object("read", "write", "fields", "modes");
    private static readonly HidFeatureCommand Read = HidFeatureCommand.Parse(Layout["read"]), Write = HidFeatureCommand.Parse(Layout["write"]);
    private static readonly int[] Fields = RazerAccessoryWire.Fields(Layout["fields"], 3, Read.Size);
    private static readonly PackJson Codes = Layout["modes"].Object("half", "quarter", "off");
    private static readonly byte[] Modes = [Codes["half"].Byte(), Codes["quarter"].Byte(), Codes["off"].Byte()];

    static RazerSmartDimmingProtocol()
    {
        if (Read.Size != Write.Size || Read.Class != Write.Class || Read.Id == Write.Id || Modes.Distinct().Count() != Modes.Length)
            throw Layout.Error("invalid-dimming-layout");
    }

    public static byte[] CreateGetRequest(byte transactionId, byte profileId)
    {
        ValidateProfile(profileId);
        return RazerAccessoryWire.Encode(transactionId, Read, Fields, [profileId]);
    }

    public static byte[] CreateSetRequest(
        byte transactionId,
        byte profileId,
        bool enabled,
        RazerSmartDimmingMode mode)
    {
        ValidateProfile(profileId);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown smart dimming mode.");
        }

        return RazerAccessoryWire.Encode(transactionId, Write, Fields,
            [profileId, enabled ? (byte)1 : (byte)0, Modes[(byte)mode]]);
    }

    public static RazerSmartDimmingState Parse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, Read.Size))
            throw new InvalidOperationException("Smart dimming returned an invalid or out-of-order feature report.");

        var data = response[RazerFeatureReport.ArgumentsOffset..];
        var expectedProfile = request[RazerFeatureReport.ArgumentsOffset + Fields[0]];
        var profile = data[Fields[0]];
        if (profile != expectedProfile)
            throw new InvalidDataException($"Smart dimming answered for profile {profile} instead of {expectedProfile}.");

        var mode = Array.IndexOf(Modes, data[Fields[2]]);
        if (mode < 0)
            throw new InvalidDataException($"Smart dimming returned an unknown mode: 0x{data[Fields[2]]:X2}.");

        // Status on read is not the enabled bit; consumers persist it and verify writes by mode.
        return new(profile, data[Fields[1]], (RazerSmartDimmingMode)mode);
    }

    private static void ValidateProfile(byte profileId)
    {
        if (profileId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profileId), profileId, "Profile ids are one-based.");
        }
    }
}
