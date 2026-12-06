using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// A profile without mappings must give back the physical keys its predecessor borrowed.
internal sealed class RazerSoftwareBindingProfileTransition(RazerHidDeviceService service) : IAsyncDisposable
{
    private readonly List<(RazerHidDeviceConnection Device, RazerHidButtonAssignment Assignment)> _undo = [];
    private bool _committed;

    internal async Task ApplyAsync(ProfileDefinition previous, ProfileDocument target,
        IReadOnlyList<RazerHidDeviceConnection> connections, PowerSourceKind power, CancellationToken token)
    {
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (input, binding) in Bindings(previous, enabledOnly: false))
        {
            if (Find(binding, connections) is not { } device) continue;
            affected.Add(device.InstanceId);
            var current = await service.GetButtonAssignmentAsync(device, binding.ButtonId, binding.Layer, token);
            var owned = Assignment(input, binding);
            if (owned is null || current.FunctionId != owned.FunctionId || !current.Data.SequenceEqual(owned.Data)) continue;
            await WriteAsync(device, new(binding.ButtonId, binding.Layer,
                binding.OriginalFunctionId, binding.OriginalData), token);
        }

        var incoming = Bindings(target.Profiles[target.ActiveProfileName], enabledOnly: true).ToArray();
        foreach (var (_, binding) in incoming)
            if (Find(binding, connections) is { } device) affected.Add(device.InstanceId);

        // Explicit target mappings win over the restored originals.
        foreach (var device in connections.Where(device => affected.Contains(device.InstanceId)))
        {
            var resolved = ProfileResolver.Resolve(target, device.ToDescriptor(), power);
            var mappings = device.Definition.Category == DeviceCategory.Mouse
                ? resolved.Viper.ButtonMappings : resolved.Keyboard.ButtonMappings;
            foreach (var mapping in mappings ?? [])
                if (mapping.FunctionId is { } function)
                    await WriteAsync(device, new(mapping.ButtonId, mapping.Mode ?? 0, function, mapping.FunctionData ?? []), token);
        }
        foreach (var (input, binding) in incoming)
            if (Find(binding, connections) is { } device && Assignment(input, binding) is { } assignment)
                await WriteAsync(device, assignment, token);
    }

    private async Task WriteAsync(RazerHidDeviceConnection device, RazerHidButtonAssignment assignment, CancellationToken token)
    {
        var current = await service.GetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode, token);
        if (current.FunctionId == assignment.FunctionId && current.Data.SequenceEqual(assignment.Data)) return;
        // Record before writing: a failed readback can follow a successful hardware write.
        _undo.Add((device, current));
        await service.SetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode,
            assignment.FunctionId, assignment.Data, token);
    }

    internal void Commit() => _committed = true;

    public async ValueTask DisposeAsync()
    {
        if (_committed) return;
        List<Exception> errors = [];
        foreach (var (device, assignment) in _undo.AsEnumerable().Reverse())
        {
            try
            {
                await service.SetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode,
                    assignment.FunctionId, assignment.Data, CancellationToken.None);
            }
            catch (Exception exception) { errors.Add(exception); }
        }
        _undo.Clear();
        if (errors.Count > 0) throw new IOException("Could not restore the previous button assignments.", new AggregateException(errors));
    }

    private static RazerHidDeviceConnection? Find(MacroSoftwareBinding binding,
        IReadOnlyList<RazerHidDeviceConnection> connections)
    {
        var matches = connections.Where(device => device.IsReady &&
            RazerProductAliases.Canonical(device.Definition.ProductId) == RazerProductAliases.Canonical(binding.ProductId) &&
            (string.IsNullOrWhiteSpace(binding.InstanceId) ||
                StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, device.InstanceId))).ToArray();
        if (matches.Length > 1) throw new InvalidOperationException("The software binding does not identify one connected device.");
        return matches.SingleOrDefault();
    }

    private static IEnumerable<(MacroInput Input, MacroSoftwareBinding Binding)> Bindings(ProfileDefinition profile, bool enabledOnly)
    {
        var seen = new HashSet<(ushort, string, byte, byte)>();
        foreach (var macro in profile.Macros.Concat(profile.SystemMacros).Where(macro => !enabledOnly || macro.Enabled))
        foreach (var trigger in macro.AllTriggers)
        {
            var binding = trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
            if (binding is null || RazerKeypadInputCatalog.UsesHostMapping(binding.ProductId) ||
                RazerLegacyMouseMappingCatalog.Find(binding.ProductId) is not null) continue;
            if (seen.Add((RazerProductAliases.Canonical(binding.ProductId), binding.InstanceId?.ToUpperInvariant() ?? "",
                    binding.ButtonId, binding.Layer))) yield return (trigger.Input, binding);
        }
    }

    private static RazerHidButtonAssignment? Assignment(MacroInput input, MacroSoftwareBinding binding)
    {
        if (RazerSoftwareMacroAssignmentPolicy.NeedsOff(input))
            return new(binding.ButtonId, binding.Layer, RazerHidMappingFunctions.Off, []);
        if (input.Kind is MacroInputKind.MouseButton or MacroInputKind.MouseWheel)
            return new(binding.ButtonId, binding.Layer, RazerHidMappingFunctions.ButtonCode,
                [RazerSoftwareMacroAssignmentPolicy.SelfMappingButtonCode(input, binding.ButtonId)]);
        if (input.Kind == MacroInputKind.Keyboard &&
            RazerHidMappingActions.NativeKeyboardAssignment(binding.ButtonId, binding.ProductId) is { } native)
            return new(binding.ButtonId, binding.Layer, native.FunctionId, native.Data);
        return null;
    }
}
