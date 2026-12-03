using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Private Razer inputs need Off; Naga side keys and extra mouse buttons must keep
/// reporting their fixed device input so the device-scoped host can suppress it.
/// </summary>
public static class RazerSoftwareMacroAssignmentPolicy
{
    public static bool CanAssign(MacroInput input, ushort? physicalProductId = null) =>
        input.Kind != MacroInputKind.NagaSideButton ||
        input.SideButton is >= 1 and <= 12 && input.DeviceId is > 0 and <= ushort.MaxValue &&
        RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(
            physicalProductId ?? (ushort)input.DeviceId);

    public static bool NeedsOff(MacroInput input) =>
        input.Kind is MacroInputKind.RazerKey or MacroInputKind.DeviceButton;

    // Preserve observable device input rather than disabling the source of a software binding.
    public static bool NeedsSelfMapping(MacroInput input) =>
        input.Kind == MacroInputKind.NagaSideButton ||
        input.Kind == MacroInputKind.MouseButton && input.MouseButton is >= 6 and <= 10;

    public static bool NeedsDeviceAssignment(MacroInput input) =>
        NeedsOff(input) || NeedsSelfMapping(input);
}
