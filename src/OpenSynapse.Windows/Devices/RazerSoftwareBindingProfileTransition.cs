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
    private readonly List<(RazerHidDeviceConnection Device, RazerHidButtonAssignment? Assignment, byte? Profile)> _undo = [];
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

        // Outgoing bindings belong to the old slot. Select and verify the destination
        // before incoming bindings or the caller's host runtime read its button table.
        foreach (var device in connections.Where(device => device.IsReady &&
                     device.Definition.Category == DeviceCategory.Mouse))
        {
            var profile = ProfileResolver.Resolve(target, device.ToDescriptor(), power).Viper;
            if (profile.ActiveOnboardProfileId is not { } requested) continue;
            if (requested is <= 0 or > byte.MaxValue)
                throw new InvalidDataException($"Invalid onboard profile {requested}.");
            await SelectProfileAsync(device, (byte)requested, token);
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
                {
                    if (!RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(device.Definition.ProductId,
                            mapping.ButtonId, mapping.Extra, out var buttonId))
                        throw new InvalidDataException("The saved mapping has no supported firmware key.");
                    await WriteAsync(device, new(buttonId, mapping.Mode ?? 0, function, mapping.FunctionData ?? []), token);
                }
        }
        foreach (var (input, binding) in incoming)
            if (Find(binding, connections) is { } device && Assignment(input, binding) is { } assignment)
                await WriteAsync(device, assignment, token);
    }

    private Task WriteAsync(RazerHidDeviceConnection device, RazerHidButtonAssignment assignment, CancellationToken token) =>
        service.RunExclusiveAsync(device, async ct =>
        {
            var current = await service.GetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode, ct);
            if (current.FunctionId == assignment.FunctionId && current.Data.SequenceEqual(assignment.Data)) return;
            // Record before writing: a failed readback can follow a successful hardware write.
            _undo.Add((device, current, null));
            await service.SetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode,
                assignment.FunctionId, assignment.Data, ct);
        }, token);

    private Task SelectProfileAsync(RazerHidDeviceConnection device, byte requested, CancellationToken token) =>
        service.RunExclusiveAsync(device, async ct =>
        {
            if (!device.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) ||
                !device.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite))
                throw new NotSupportedException("The destination onboard profile cannot be read and selected.");
            var previous = await service.GetActiveOnboardProfileIdAsync(device, ct);
            if (previous == requested) return;
            if (previous == 0)
                throw new InvalidDataException("The current onboard profile is unavailable.");
            // A write can land even when its readback fails. Save the old slot first.
            _undo.Add((device, null, previous));
            await SetAndVerifyProfileAsync(device, requested, ct);
        }, token);

    private async Task SetAndVerifyProfileAsync(RazerHidDeviceConnection device, byte requested, CancellationToken token)
    {
        await service.SetActiveOnboardProfileIdAsync(device, requested, token);
        var actual = await service.GetActiveOnboardProfileIdAsync(device, token);
        if (actual != requested)
            throw new InvalidOperationException($"The device kept onboard profile {actual} instead of {requested}.");
    }

    internal void Commit() => _committed = true;

    public async ValueTask DisposeAsync()
    {
        if (_committed) return;
        List<Exception> errors = [];
        var unavailableSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (device, assignment, profile) in _undo.AsEnumerable().Reverse())
        {
            // A failed slot restore must not send the old slot's assignments to the new one.
            if (unavailableSlots.Contains(device.InstanceId)) continue;
            try
            {
                if (profile is { } previous)
                    await service.RunExclusiveAsync(device, token =>
                        SetAndVerifyProfileAsync(device, previous, token), CancellationToken.None);
                else if (assignment is not null)
                    await service.SetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode,
                        assignment.FunctionId, assignment.Data, CancellationToken.None);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
                if (profile is not null) unavailableSlots.Add(device.InstanceId);
            }
        }
        _undo.Clear();
        if (errors.Count > 0) throw new IOException("Could not restore the previous onboard profile and button assignments.", new AggregateException(errors));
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
