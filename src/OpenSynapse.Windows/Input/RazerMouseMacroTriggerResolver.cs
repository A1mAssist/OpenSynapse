using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Resolves a mouse mapping button id to the trigger the macro runtime sees.
/// Naga firmware ids and private report codes occupy separate namespaces.
/// </summary>
public static class RazerMouseMacroTriggerResolver
{
    private static readonly HashSet<ushort> HyperShiftSideButtonProducts =
    [
        0x00AA, 0x00AB, 0x00AC,
        0x0099, 0x00CB, 0x00CC, 0x00CD, 0x00CE, 0x00D6, 0x00D7, 0x00D8,
        0x00E2, 0x00E3, 0x00E4,
        0xB00A, 0xB00B, 0xB00C,
    ];

    // The Basilisk X HyperSpeed reports its side pair as usages 9/10, which no
    // game reads; without this reader the buttons do nothing outside Synapse.
    // The Viper's right-side pair is firmware ids 6/7: they emit DKM_M_03/04
    // (private keys 34/35), not HID usages 6/7, so they resolve through the
    // bundle map below instead of the extra-mouse path.
    private static readonly HashSet<ushort> ExtraMouseButtonProducts =
    [
        0x0083,
    ];

    internal static bool SupportsExtraMouseButtons(ushort productId) =>
        ExtraMouseButtonProducts.Contains(productId);

    public static MacroInput? Resolve(ushort productId, byte buttonId, bool isNaga)
    {
        // The mapping page uses the standard button ids: 1 left, 2 right, 3 middle,
        // 4 back, 5 forward. Only 4/5 used to resolve, so a left-click macro could
        // never be bound from the key page.
        if (buttonId is >= 1 and <= 5)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.MouseButton,
                MouseButton = buttonId,
            };
        }

        if (isNaga && RazerNagaSideButtonResolver.ResolveFirmware(productId, buttonId) is { } naga)
        {
            return naga;
        }

        if (SupportsExtraMouseButtons(productId) &&
            buttonId is >= 6 and <= 10)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.MouseButton,
                MouseButton = buttonId,
            };
        }

        // The mapping page names the wheel directions as button ids 9/10; the
        // input hook reports them as a wheel delta, so bind the macro to that.
        if (buttonId is 0x09 or 0x0A)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.MouseWheel,
                WheelDelta = buttonId == 0x09 ? 120 : -120,
            };
        }

        if (buttonId is 0x34 or 0x35 or 0x68 or 0x69)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.MouseWheel,
                WheelHorizontal = true,
                WheelDelta = buttonId is 0x35 or 0x69 ? 120 : -120,
            };
        }

        // The HyperShift layer reports the side buttons as DKM_M_03/M_04
        // (Previous/Next), which the mapping page exposes as 0x22/0x23.
        if (HyperShiftSideButtonProducts.Contains(productId) &&
            buttonId is 0x22 or 0x23)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.MouseButton,
                MouseButton = buttonId == 0x22 ? 4 : 5,
            };
        }

        // The mapping page reports its own button id; the private key stream reports
        // the DKM code. Resolve through the per-product bundle map first.
        // 0078 firmware lists its DPI-cycle key as 0x0E; Synapse names it DKM_SB_03 (82).
        if (productId == 0x0078 && buttonId == 0x0E)
            return new MacroInput { Kind = MacroInputKind.RazerKey, DeviceId = productId, RazerKeyCode = 82 };
        if (RazerSpecialKeyMap.TryResolve(productId, buttonId, out var razerKeyCode))
        {
            return new MacroInput
            {
                Kind = MacroInputKind.RazerKey,
                DeviceId = productId,
                RazerKeyCode = razerKeyCode,
            };
        }

        return !isNaga && RazerPrivateKeyCatalog.IsPrivate(productId, buttonId)
            ? new MacroInput
            {
                Kind = MacroInputKind.RazerKey,
                DeviceId = productId,
                RazerKeyCode = buttonId,
            }
            : null;
    }
}
