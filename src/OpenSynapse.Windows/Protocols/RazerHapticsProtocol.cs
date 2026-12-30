using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Haptics control state from the class 0x04 control command.</summary>
public readonly record struct RazerHapticsControlState(bool Enabled, ushort Strength);

/// <summary>
/// Haptics control from the AudioAvnera device class used by the 0528, 0576 and
/// 056B middleware bundles. The JS command tuples are:
/// get [0xFD, 0x04, 0x02, 0xF1, 0x03, 0x20, 0x00] and
/// set [0xFF, 0x04, 0x02, 0xF1, 0x06, 0x20].
/// The first byte is the 64-byte transport direction marker (0xFD read, 0xFF
/// write); 0x04 is the command class and 0x02 the command id. The set payload is
/// [enabled, strength low, strength high], and the get response returns the same
/// three fields. Strength is a raw little-endian 16-bit value: the middleware
/// writes a.l7(value) then a.E4(value), and parses with a.Jz(high, low). Its unit
/// is not defined by the JS, so this class keeps it raw.
/// The 91-byte feature-report envelope has no direction byte, so the getter uses
/// Razer's standard read bit (0x02 | 0x80 = 0x82); the setter keeps the literal
/// 0x02 from the JS tuple.
/// </summary>
public static class RazerHapticsProtocol
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-haptics").Object(
        "avnera", "interhaptics", "sensa", "billie");
    private static readonly PackJson Spec = Definition["avnera"].Object("get", "set", "enable", "strengthLE");
    private static readonly HidFeatureCommand Get = HidFeatureCommand.Parse(Spec["get"]);
    private static readonly HidFeatureCommand Set = HidFeatureCommand.Parse(Spec["set"]);
    private static readonly int Enable = Spec["enable"].Integer(0, Set.Size - 3);
    private static readonly int Strength = Spec["strengthLE"].Integer(Enable + 1, Set.Size - 2);
    public static byte CommandClass => Set.Class;
    public static byte SetCommandId => Set.Id;
    public static byte GetCommandId => Get.Id;
    public static int PayloadSize => Set.Size;
    public const int MaxStrength = ushort.MaxValue;

    public static byte[] CreateGetHapticsControlRequest(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, Get.Size, Get.Class, Get.Id, []);

    public static byte[] CreateSetHapticsControlRequest(
        byte transactionId,
        bool enabled,
        int strength)
    {
        if (strength is < 0 or > MaxStrength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(strength),
                strength,
                $"Haptics strength is a raw 16-bit value from 0 to {MaxStrength}.");
        }

        var arguments = new byte[Set.Size];
        arguments[Enable] = enabled ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(arguments.AsSpan(Strength), (ushort)strength);
        return RazerFeatureReport.CreateRequest(transactionId, Set.Size, Set.Class, Set.Id, arguments);
    }

    public static RazerHapticsControlState ParseHapticsControl(
        ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.Matches(request, response) ||
            !RazerFeatureReport.IsAcceptedStatus(response[1]) ||
            response[RazerFeatureReport.DataSizeOffset] < PayloadSize ||
            response[RazerFeatureReport.DataSizeOffset] > RazerFeatureReport.Length - RazerFeatureReport.ArgumentsOffset - 2)
            throw new InvalidOperationException("Razer haptics control returned an invalid or unsuccessful feature report.");

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        return new(arguments[Enable] != 0, BinaryPrimitives.ReadUInt16LittleEndian(arguments[Strength..]));
    }
}
