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
    public const byte CommandClass = 0x07;
    public const byte GetCommandId = 0x93;
    public const byte SetCommandId = 0x13;
    public const byte FrameArguments = 3;

    public static byte[] CreateGetRequest(byte transactionId, byte profileId)
    {
        ValidateProfile(profileId);
        return RazerFeatureReport.CreateRequest(
            transactionId,
            FrameArguments,
            CommandClass,
            GetCommandId,
            [profileId, 0x00, 0x00]);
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

        return RazerFeatureReport.CreateRequest(
            transactionId,
            FrameArguments,
            CommandClass,
            SetCommandId,
            [profileId, enabled ? (byte)0x01 : (byte)0x00, (byte)mode]);
    }

    public static RazerSmartDimmingState Parse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, FrameArguments))
        {
            throw new InvalidOperationException(
                "Smart dimming returned an invalid or out-of-order feature report.");
        }

        var data = response.Slice(RazerFeatureReport.ArgumentsOffset, response[RazerFeatureReport.DataSizeOffset]);
        var expectedProfile = request[RazerFeatureReport.ArgumentsOffset];
        if (data[0] != expectedProfile)
        {
            throw new InvalidDataException(
                $"Smart dimming answered for profile {data[0]} instead of {expectedProfile}.");
        }

        if (data[2] > (byte)RazerSmartDimmingMode.Off)
        {
            throw new InvalidDataException($"Smart dimming returned an unknown mode: 0x{data[2]:X2}.");
        }

        // 7846 exposes [profileId, status, mode]. The firmware does not return the
        // enabled bit on reads; callers persist it and verify a write by its mode.
        return new RazerSmartDimmingState(data[0], data[1], (RazerSmartDimmingMode)data[2]);
    }

    private static void ValidateProfile(byte profileId)
    {
        if (profileId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profileId), profileId, "Profile ids are one-based.");
        }
    }
}
