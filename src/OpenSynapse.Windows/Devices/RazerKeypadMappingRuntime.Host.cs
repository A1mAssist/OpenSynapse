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
    IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment>? Seed = null);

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
    internal static bool IsMouseWheelButton(byte buttonId) => buttonId is 0x09 or 0x0A;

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
        RazerHidMappingFunctions.Win8ShortcutsKey;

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
            if (!CanExpress(functionId))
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
        Action<MacroInput, bool, bool>? inputCallback = null)
    {
        var options = new HostMappingRuntimeOptions(
            ValidateButton: static (_, _) => { },
            DefaultAssignment: static (button, mode) =>
                new RazerHidButtonAssignment(button, mode, RazerHidMappingFunctions.Off, []),
            IsWheel: IsMouseWheelButton,
            ValidateAssignment: static _ => { },
            Trigger: button => RazerMouseMacroTriggerResolver.Resolve(productId, button, isNaga: false)
                ?? new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = button },
            Seed: assignments);
        return new RazerKeypadMappingRuntime(instanceId, sink, options, inputCallback, null, productId);
    }
}
