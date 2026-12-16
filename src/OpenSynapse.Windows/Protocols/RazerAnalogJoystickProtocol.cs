namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerAnalogJoystickMappingMode(byte ProfileId, byte MappingMode);

/// <summary>
/// Controller button ids from the Huntsman V3 Pro middleware bundle.
/// </summary>
public enum RazerControllerButton : byte
{
    A = 32,
    B = 33,
    X = 34,
    Y = 35,
    LeftBumper = 36,
    RightBumper = 37,
    LeftTrigger = 38,
    RightTrigger = 39,
    LeftStick = 40,
    RightStick = 41,
    Start = 42,
    Back = 43,
    DPadUp = 44,
    DPadDown = 45,
    DPadLeft = 46,
    DPadRight = 47,
    L_Shoulder = 48,
    R_Shoulder = 49,
    Guide = 50,
    LeftStickUp = 128,
    LeftStickDown = 129,
    LeftStickLeft = 130,
    LeftStickRight = 131,
    RightStickUp = 132,
    RightStickDown = 133,
    RightStickLeft = 134,
    RightStickRight = 135,
}

/// <summary>
/// Protocol 2 analog-joystick report/mapping commands from the Huntsman V3 Pro bundle.
/// The Get/Set ids are adjacent (0xB8/0x38 and 0xB9/0x39).
/// </summary>
public static class RazerAnalogJoystickProtocol
{
    private const byte CommandClass = 0x02;
    private const byte GetReportMode = 0xB8;
    private const byte SetReportMode = 0x38;
    private const byte GetMappingMode = 0xB9;
    private const byte SetMappingMode = 0x39;
    private const ushort HuntsmanV3ProProductId = 0x02A6;
    private const byte HuntsmanV3ProKeyLFirmwareId = 39;

    /// <summary>
    /// Firmware key ids exposed by the existing analog-joystick editor for every
    /// analog keyboard generation.
    /// </summary>
    public static IReadOnlyList<byte> DefaultJoystickKeyIds { get; } = Array.AsReadOnly<byte>(
    [
        18, 31, 32, 33, 17, 19, 20, 26, 21, 35,
        61, 44, 58, 60, 16, 2, 3, 4, 5,
    ]);

    /// <summary>
    /// Bundle 6737 for 02A6 defines these four controller inputs with firmware ids
    /// 132..135. Other analog-keyboard bundles share the conversion code, so the
    /// extra directions stay scoped to the product whose controller table was verified.
    /// </summary>
    public static bool SupportsRightStickDirections(ushort productId) =>
        productId == HuntsmanV3ProProductId;

    /// <summary>
    /// 02A6 bundle 6737 maps KEY_L to firmware id 39. The key is only offered in
    /// the joystick editor after the keyboard has answered actuation plus rapid
    /// trigger readbacks for that id; the shared AnalogInput marker alone is not
    /// enough evidence for hardware support.
    /// </summary>
    public static bool SupportsExtraJoystickKey(
        ushort productId,
        byte keyId,
        bool readbackConfirmed) =>
        productId == HuntsmanV3ProProductId &&
        keyId == HuntsmanV3ProKeyLFirmwareId &&
        readbackConfirmed;

    public static IReadOnlyList<byte> GetJoystickKeyIds(
        ushort productId,
        bool huntsmanKeyLReadbackConfirmed)
    {
        if (!SupportsExtraJoystickKey(
                productId,
                HuntsmanV3ProKeyLFirmwareId,
                huntsmanKeyLReadbackConfirmed))
        {
            return DefaultJoystickKeyIds;
        }

        return Array.AsReadOnly<byte>(
            [.. DefaultJoystickKeyIds, HuntsmanV3ProKeyLFirmwareId]);
    }

    public static bool IsRightStickDirection(RazerControllerButton button) =>
        button is RazerControllerButton.RightStickUp or
            RazerControllerButton.RightStickDown or
            RazerControllerButton.RightStickLeft or
            RazerControllerButton.RightStickRight;

    public static byte[] CreateGetReportModeRequest(byte transactionId) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 1, CommandClass, GetReportMode, new byte[] { 0x00 });

    public static byte[] CreateSetReportModeRequest(byte transactionId, byte reportMode) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 1, CommandClass, SetReportMode, new[] { reportMode });

    public static byte[] CreateGetMappingModeRequest(byte transactionId, byte profileId) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 2, CommandClass, GetMappingMode, new[] { profileId, (byte)0x00 });

    public static byte[] CreateSetMappingModeRequest(
        byte transactionId,
        byte profileId,
        byte mappingMode) =>
        RazerFeatureReport.CreateRequest(
            transactionId, 2, CommandClass, SetMappingMode, new[] { profileId, mappingMode });

    public static byte ParseReportMode(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 1)[0];

    public static RazerAnalogJoystickMappingMode ParseMappingMode(ReadOnlySpan<byte> response)
    {
        var data = RazerHidStandardProtocol.Arguments(response, 2);
        return new RazerAnalogJoystickMappingMode(data[0], data[1]);
    }
}
