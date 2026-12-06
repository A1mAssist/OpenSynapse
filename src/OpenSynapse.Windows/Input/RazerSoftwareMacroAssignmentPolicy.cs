using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Private Razer inputs need Off; Naga side keys and extra mouse buttons must keep
/// reporting their fixed device input so the device-scoped host can suppress it.
/// Software wheel bindings must report one pulse instead of firmware turbo.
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
        input.Kind is MacroInputKind.NagaSideButton or MacroInputKind.MouseWheel ||
        input.Kind == MacroInputKind.MouseButton && input.MouseButton is >= 6 and <= 10;

    public static bool NeedsDeviceAssignment(MacroInput input) =>
        NeedsOff(input) || NeedsSelfMapping(input);

    public static byte SelfMappingButtonCode(MacroInput input, byte buttonId)
    {
        if (input.Kind != MacroInputKind.MouseWheel) return buttonId;
        // Tilt source ids 0x34/35 emit wheel output codes 0x68/69.
        if (input.WheelHorizontal) return input.WheelDelta > 0 ? (byte)0x69 : (byte)0x68;
        return input.WheelDelta > 0 ? (byte)0x09 : (byte)0x0A;
    }
}
