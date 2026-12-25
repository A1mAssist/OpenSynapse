using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal static class RazerHostKeyboard
{
    internal static async Task<string> RequireFilterAsync(RazerHidDeviceConnection connection, CancellationToken token)
    {
        if (!connection.IsReady || !connection.UsesHostKeyboard || !RazerHostKeyboardCatalog.IsCandidate(connection.Definition.ProductId))
            throw new InvalidOperationException("This keyboard does not use software mappings.");
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe")))
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.RecoveryMissing,
                "Keyboard recovery host is missing.");
        var pid = connection.Definition.ProductId;
        return await RazerFilterEndpointDiscovery.DiscoverForFeatureAsync(connection.DevicePath!, pid, true, token)
            .ConfigureAwait(false) ?? throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.DriverMissing,
                $"Keyboard {pid:X4} needs its matching Razer keyboard filter and RZCONTROL endpoint.");
    }

    internal static bool IsDefault(int productId, RazerHidButtonAssignment assignment)
    {
        var native = RazerHostKeyboardCatalog.DefaultAssignment(productId, assignment.ButtonId, assignment.Mode);
        return assignment.FunctionId == native.FunctionId && assignment.Data.SequenceEqual(native.Data);
    }

    internal static void Validate(int productId, RazerHidButtonAssignment assignment)
    {
        if (!RazerHostKeyboardCatalog.CanAssign(productId, assignment.ButtonId, assignment.Mode) ||
            !RazerHostKeyboardCatalog.TryGetHook(productId, assignment.ButtonId, out _) ||
            !RazerKeypadInputCatalog.IsSupportedAction(assignment.FunctionId, assignment.Data))
            throw new NotSupportedException($"Unsupported keyboard mapping {productId:X4}/{assignment.ButtonId:X2}/{assignment.Mode}.");
    }

    internal static IReadOnlyList<ButtonMappingProfile> EffectiveMappings(ProfileDefinition profile, RazerHidDeviceConnection device)
    {
        var key = ProfileResolver.GetDeviceKey(device.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(profile, key) ||
            profile.Devices.GetValueOrDefault(key)?.Keyboard.HostButtonMappings is not { Count: > 0 } stored) return [];

        // A disabled macro keeps its binding on disk, but must give back the original action immediately.
        List<ButtonMappingProfile>? active = null;
        foreach (var macro in profile.Macros.Concat(profile.SystemMacros).Where(m => !m.Enabled))
        foreach (var trigger in macro.AllTriggers)
        {
            var binding = trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
            if (binding is not { HostKeyboard: true } || binding.ProductId != device.Definition.ProductId ||
                !StringComparer.OrdinalIgnoreCase.Equals(device.InstanceId, binding.InstanceId)) continue;
            active ??= [.. stored];
            var index = active.FindIndex(m => m.ButtonId == binding.ButtonId && (m.Mode ?? 0) == binding.Layer &&
                m.FunctionId == RazerHidMappingFunctions.Off);
            if (index >= 0) active[index] = RazerHidMappingActions.ToProfileMapping(binding.ButtonId, binding.Layer,
                binding.OriginalFunctionId, binding.OriginalData, null);
        }
        return active ?? stored;
    }

    internal static RazerHidButtonAssignment[] Assignments(int productId, IEnumerable<ButtonMappingProfile> mappings)
    {
        var assignments = new Dictionary<(byte, byte), RazerHidButtonAssignment>();
        foreach (var mapping in mappings)
        {
            if (mapping.FunctionId is not { } function || mapping.Mode is > 1)
                throw new InvalidDataException("Invalid keyboard software mapping.");
            var assignment = new RazerHidButtonAssignment(mapping.ButtonId, mapping.Mode ?? 0, function,
                mapping.FunctionData?.ToArray() ?? []);
            Validate(productId, assignment);
            if (!IsDefault(productId, assignment)) assignments[(assignment.ButtonId, assignment.Mode)] = assignment;
        }
        return assignments.Values.OrderBy(a => a.ButtonId).ThenBy(a => a.Mode).ToArray();
    }

    internal static (ushort ScanCode, ushort Flag)[] Hooks(int productId, IEnumerable<RazerHidButtonAssignment> assignments) =>
        assignments.Select(a => RazerHostKeyboardCatalog.TryGetHook(productId, a.ButtonId, out var hook)
            ? hook : throw new NotSupportedException("Unknown keyboard input.")).Distinct().ToArray();
}

public sealed partial class RazerKeypadMappingRuntime
{
    // Once the ordered filter stream reports Fn, ignore late mirrors from the private HID collection.
    private const int FilterFn = 2;
    private int _keyboardFn;

    internal static MacroInput KeyboardTrigger(ushort productId, string instanceId, byte button)
    {
        if (!RazerHostKeyboardCatalog.TryGetHook(productId, button, out var hook))
            throw new NotSupportedException("Unknown keyboard input.");
        var extended = hook.Flag == 2;
        var vk = MapVirtualKey((uint)(hook.ScanCode | (extended ? 0xE000 : 0)), 3);
        return new MacroInput { Kind = MacroInputKind.DeviceButton, DeviceId = productId, KeyboardUsage = button,
            InstanceId = instanceId, ScanCode = hook.ScanCode, Extended = extended, VirtualKey = vk == 0 ? 0xFF : (int)vk };
    }

    internal static RazerKeypadMappingRuntime CreateForKeyboard(string instanceId, ushort productId,
        IMacroInputSink sink, Action<MacroInput, bool, bool> onInput, Action<IReadOnlyCollection<MacroInput>>? held = null) =>
        new(instanceId, sink, new HostMappingRuntimeOptions(
            (button, mode) =>
            {
                if (mode > 1 || !RazerHostKeyboardCatalog.TryGetHook(productId, button, out _))
                    throw new NotSupportedException("Unknown keyboard input.");
            },
            (button, mode) => RazerHostKeyboardCatalog.DefaultAssignment(productId, button, mode),
            _ => false, assignment => RazerHostKeyboard.Validate(productId, assignment),
            button => KeyboardTrigger(productId, instanceId, button)), onInput, held, productId);

    internal void ObserveKeyboardFn(MacroInput input, bool down)
    {
        if (input.DeviceId == ProductId && input.RazerKeyCode == 1 &&
            StringComparer.OrdinalIgnoreCase.Equals(input.InstanceId, _instanceId))
            Interlocked.CompareExchange(ref _keyboardFn, down ? 1 : 0, down ? 0 : 1);
    }

    internal Task ProcessKeyboardAsync(BladeMappingInputEvent input)
    {
        if (input.Kind == BladeMappingInputKind.RazerKey && input.Code == 1)
            Volatile.Write(ref _keyboardFn, FilterFn | (input.IsDown ? 1 : 0));
        if (input.Kind != BladeMappingInputKind.Keyboard ||
            !RazerHostKeyboardCatalog.TryResolveInput(ProductId, input, out var button)) return Task.CompletedTask;
        var assignments = _assignments;
        return assignments.ContainsKey((button, 0)) || assignments.ContainsKey((button, 1))
            ? ProcessButtonAsync(button, input.IsDown) : Task.CompletedTask;
    }

    internal bool HasKeyboardAssignments(IReadOnlyList<RazerHidButtonAssignment> next)
    {
        var current = _assignments;
        return current.Count == next.Count && next.All(a => current.TryGetValue((a.ButtonId, a.Mode), out var previous) &&
            previous.FunctionId == a.FunctionId && previous.Data.SequenceEqual(a.Data));
    }

    internal RazerHidButtonAssignment[] KeyboardAssignments() => _assignments.Values.ToArray();
}
