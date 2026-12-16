using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// The press/hold/release machine in <see cref="RazerKeypadMappingRuntime"/> is
/// device-neutral; only the input vocabulary differs. A mouse supplies its own
/// through this record instead of the keypad catalog.
/// </summary>
internal sealed record HostMappingRuntimeOptions(
    Action<byte, byte> ValidateButton,
    Func<byte, byte, RazerHidButtonAssignment> DefaultAssignment,
    Func<byte, bool> IsWheel,
    Action<RazerHidButtonAssignment> ValidateAssignment,
    Func<byte, MacroInput> Trigger,
    IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment>? Seed = null,
    Func<MacroInput, bool, bool, bool>? TryHandleInput = null,
    Func<RazerHidButtonAssignment, bool, CancellationToken, Task>? NativeAction = null);

public sealed partial class RazerKeypadMappingRuntime
{
    private static HostMappingRuntimeOptions KeypadOptions(ushort productId, string instanceId) => new(
        (button, mode) => RazerKeypadInputCatalog.ValidateInput(button, mode, productId),
        (button, mode) => RazerKeypadInputCatalog.GetDefaultAssignment(button, mode, productId),
        button => RazerKeypadInputCatalog.IsWheelInput(button, productId),
        assignment => RazerKeypadInputCatalog.ValidateAssignment(assignment, productId),
        button => new MacroInput
        {
            Kind = MacroInputKind.RazerKey,
            DeviceId = productId,
            InstanceId = instanceId,
            RazerKeyCode = button,
        });

    /// <summary>
    /// The mouse mapping page uses button ids 4/5 for back/forward and 9/10 for
    /// the wheel directions, which is exactly what the filter reports.
    /// </summary>
    internal static bool IsMouseWheelButton(byte buttonId) => buttonId is 0x09 or 0x0A or 0x34 or 0x35 or 0x68 or 0x69;

    /// <summary>
    /// Function ids the host renderer can reproduce. A row with any other
    /// function stays with the firmware: hooking it would suppress the button
    /// and then produce nothing.
    /// </summary>
    internal static bool CanExpress(byte functionId) => functionId is
        RazerHidMappingFunctions.Off or
        RazerHidMappingFunctions.ButtonCode or
        RazerHidMappingFunctions.KeyCode or
        RazerHidMappingFunctions.MediaKeys or
        RazerHidMappingFunctions.DoubleClick or
        RazerHidMappingFunctions.ModeButtonkey or
        RazerHidMappingFunctions.TurboModeKey or
        RazerHidMappingFunctions.TurboModeButton or
        RazerHidMappingFunctions.Win8ShortcutsKey or
        RazerKeypadInputCatalog.HostNextKeymapFunction or
        RazerKeypadInputCatalog.HostPreviousKeymapFunction or
        RazerKeypadInputCatalog.HostGamepadAxisFunction or
        RazerKeypadInputCatalog.HostGamepadButtonFunction;

    private static bool IsSupportedMouseAction(byte functionId, IReadOnlyList<byte>? data) =>
        data is not null && functionId switch
        {
            RazerHidMappingFunctions.TurboModeKey => data.Count == 4 &&
                (data[2] != 0 || data[3] != 0) &&
                RazerKeypadInputCatalog.IsSupportedAction(RazerHidMappingFunctions.KeyCode, [data[0], data[1]]),
            RazerHidMappingFunctions.TurboModeButton => data.Count == 3 &&
                (data[1] != 0 || data[2] != 0) &&
                RazerKeypadInputCatalog.IsSupportedAction(RazerHidMappingFunctions.ButtonCode, [data[0]]),
            _ => RazerKeypadInputCatalog.IsSupportedAction(functionId, data),
        };

    internal static IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> ToMouseAssignments(
        IEnumerable<ButtonMappingProfile> mappings,
        out IReadOnlyList<byte> unsupported)
    {
        var assignments = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>();
        var skipped = new SortedSet<byte>();
        foreach (var mapping in mappings)
        {
            if (mapping.FunctionId is not { } functionId) continue;
            var mode = mapping.Mode ?? 0;
            if (mode > 1 || !CanExpress(functionId) ||
                !IsSupportedMouseAction(functionId, mapping.FunctionData))
            {
                skipped.Add(mapping.ButtonId);
                continue;
            }

            assignments[(mapping.ButtonId, mode)] = new RazerHidButtonAssignment(
                mapping.ButtonId, mode, functionId, mapping.FunctionData?.ToArray() ?? []);
        }

        unsupported = skipped.ToArray();
        return assignments;
    }

    internal static RazerKeypadMappingRuntime CreateForMouse(
        string instanceId,
        ushort productId,
        IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> assignments,
        IMacroInputSink sink,
        Action<MacroInput, bool, bool>? inputCallback = null,
        Func<MacroInput, bool, bool, bool>? tryHandleInput = null,
        Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged = null,
        Func<RazerHidButtonAssignment, bool, CancellationToken, Task>? nativeAction = null)
    {
        var isNaga = RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId);
        var options = new HostMappingRuntimeOptions(
            ValidateButton: static (_, _) => { },
            DefaultAssignment: (button, mode) => isNaga &&
                RazerMappingDefaults.Get(productId, false, button, mode) is { } native ? native : new RazerHidButtonAssignment(button, mode,
                    button is >= 1 and <= 5 || IsMouseWheelButton(button) ? RazerHidMappingFunctions.ButtonCode : RazerHidMappingFunctions.Off,
                    button is >= 1 and <= 5 || IsMouseWheelButton(button) ? [button] : []),
            IsWheel: IsMouseWheelButton,
            ValidateAssignment: static _ => { },
            Trigger: button =>
            {
                var input = RazerMouseMacroTriggerResolver.Resolve(productId, button, isNaga)
                    ?? new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = button };
                input.DeviceId = isNaga ? RazerProductAliases.Canonical(productId) : productId;
                input.InstanceId = instanceId;
                return input;
            },
            Seed: assignments,
            TryHandleInput: tryHandleInput,
            NativeAction: nativeAction);
        return new RazerKeypadMappingRuntime(instanceId, sink, options, inputCallback, heldOutputsChanged, productId);
    }
}
