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
    private readonly List<RazerKeyboardMappingTransaction> _keyboards = [];
    private readonly List<(RazerHidDeviceConnection Device, RazerHidButtonAssignment[] Previous)> _hostKeyboards = [];
    private readonly List<(RazerHidDeviceConnection Device, RazerKeypadKeymapSet? Previous)> _keypads = [];
    private bool _committed;

    private sealed record Binding(RazerHidDeviceConnection Device, RazerHidButtonAssignment Owned,
        RazerHidButtonAssignment Original);

    internal async Task ApplyAsync(ProfileDefinition previous, ProfileDocument target,
        IReadOnlyList<RazerHidDeviceConnection> connections, PowerSourceKind power, CancellationToken token,
        IReadOnlyDictionary<RazerHidDeviceConnection, int?>? sourceSlots = null)
    {
        // Resolve every binding and validate every destination before releasing even
        // the first key. An ambiguous second keyboard must not change the first one.
        var targetProfile = target.Profiles[target.ActiveProfileName];
        var hostPlans = connections.Where(d => d.IsReady && d.UsesHostKeyboard)
            .Select(d => (Device: d, Assignments: RazerHostKeyboard.Assignments(d.Definition.ProductId,
                RazerHostKeyboard.EffectiveMappings(targetProfile, d)))).ToArray();
        connections = connections
            .Where(device => !device.UsesHostKeyboard && !ProfileDeviceBindings.IsExcluded(
                targetProfile, ProfileResolver.GetDeviceKey(device.ToDescriptor())))
            .ToArray();
        var outgoing = Bindings(previous, connections, enabledOnly: false);
        var incoming = Bindings(targetProfile, connections, enabledOnly: true);
        var affected = outgoing.Concat(incoming).Select(binding => binding.Device).ToHashSet();
        var source = new ProfileDocument { Profiles = { ["source"] = previous }, ActiveProfileName = "source" };
        List<(RazerHidDeviceConnection Device, RazerKeypadKeymapSet? Previous, RazerKeypadKeymapSet Target)> keypadPlans = [];
        var plans = new List<(RazerHidDeviceConnection Device, byte? Destination,
            RazerKeyboardMappingTransaction? Keyboard, List<RazerHidButtonAssignment> Mappings)>();
        foreach (var device in connections.Where(device => device.IsReady &&
                     (device.Definition.Category == DeviceCategory.Mouse || affected.Contains(device) ||
                      RazerKeypadKeymapProfiles.SupportsKeymaps(device.Definition.ProductId) &&
                      RazerHidDeviceService.UsesHostKeypadMapping(device))))
        {
            var descriptor = device.ToDescriptor();
            var resolved = ProfileResolver.Resolve(target, descriptor, power);
            if (RazerKeypadKeymapProfiles.SupportsKeymaps(device.Definition.ProductId) &&
                RazerHidDeviceService.UsesHostKeypadMapping(device))
            {
                var extras = ProfileResolver.ResolveDeviceExtras(target, descriptor, target.ActiveProfileName);
                var targetKeymaps = RazerKeypadKeymapProfiles.FromSettings(
                    resolved.Keyboard, extras, device.Definition.ProductId)
                    ?? new RazerKeypadKeymapSet(
                        [new RazerKeypadKeymapDefinition(
                            RazerKeypadMappingRuntime.DefaultKeymapId, "Keymap 1",
                            RazerHidDeviceService.ToKeypadAssignments(
                                resolved.Keyboard.ButtonMappings ?? [], device.Definition.ProductId))],
                        RazerKeypadMappingRuntime.DefaultKeymapId);
                var previousKeymaps = service.HostMappingsPaused
                    ? service.RememberedKeypadKeymaps(device)
                    : await service.GetKeypadKeymapSetAsync(device, token).ConfigureAwait(false);
                keypadPlans.Add((device, previousKeymaps, targetKeymaps));
                continue;
            }
            var mouse = device.Definition.Category == DeviceCategory.Mouse;
            var mappings = mouse ? resolved.Viper.ButtonMappings : resolved.Keyboard.ButtonMappings;
            var requested = mouse ? resolved.Viper.ActiveOnboardProfileId : null;
            RazerKeyboardMappingTransaction? keyboard = null;
            if (RazerHidDeviceService.SupportsKeyboardMappingSlots(device))
            {
                requested = resolved.Keyboard.MappingOnboardProfileId;
                if (requested is null && (mappings is { Count: > 0 } || incoming.Any(item => item.Device == device)))
                    throw new InvalidOperationException(
                        "The saved keyboard mappings are not assigned to an onboard profile. Save the mappings again before applying this profile.");
                var active = await service.RunExclusiveAsync(device,
                    ct => service.ConfirmKeyboardMappingSlotsAsync(device, requested, ct), token);
                if (outgoing.Any(item => item.Device == device))
                {
                    var expected = sourceSlots is null
                        ? ProfileResolver.Resolve(source, descriptor, power).Keyboard.MappingOnboardProfileId
                        : sourceSlots.GetValueOrDefault(device);
                    if ((sourceSlots is not null || expected.HasValue) && expected != active)
                        throw new InvalidOperationException("The current keyboard profile does not match the outgoing mappings.");
                }
                keyboard = new(service, device, active);
                _keyboards.Add(keyboard);
            }
            if (requested is <= 0 or > byte.MaxValue)
                throw new InvalidDataException($"Invalid onboard profile {requested}.");
            var assignments = new List<RazerHidButtonAssignment>();
            if (affected.Contains(device))
            {
                var keys = new HashSet<(byte, byte)>();
                foreach (var mapping in mappings ?? [])
                {
                    if (mapping.FunctionId is not { } function) continue;
                    if (!RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(device.Definition.ProductId,
                            mapping.ButtonId, mapping.Extra, out var buttonId))
                        throw new InvalidDataException("The saved mapping has no supported firmware key.");
                    var mode = mapping.Mode ?? 0;
                    if (!mouse && !keys.Add((mode, buttonId)))
                        throw new InvalidDataException("The saved mappings contain duplicate keyboard keys.");
                    var data = RazerHidMappingProtocol.PrepareAssignmentData(mouse, function, mapping.FunctionData?.ToArray() ?? []);
                    if (data is not null) assignments.Add(new(buttonId, mode, function, data));
                }
            }
            plans.Add((device, (byte?)requested, keyboard, assignments));
        }

        foreach (var (device, assignments) in hostPlans)
        {
            if (service.HostMappingsPaused) break;
            if (await service.SwapHostKeyboardAsync(device, assignments, token) is { } before)
                _hostKeyboards.Add((device, before));
        }
        foreach (var (device, destination, keyboard, mappings) in plans)
        {
            async Task ReleaseAsync(CancellationToken ct)
            {
                foreach (var item in outgoing.Where(item => item.Device == device))
                    await WriteAsync(device, item.Original, keyboard, ct, item.Owned);
            }
            async Task ReplayAsync(CancellationToken ct)
            {
                foreach (var assignment in mappings) await WriteAsync(device, assignment, keyboard, ct);
                foreach (var item in incoming.Where(item => item.Device == device))
                    await WriteAsync(device, item.Owned, keyboard, ct);
            }
            if (keyboard is not null)
            {
                if (outgoing.Any(item => item.Device == device))
                    await keyboard.ApplyAsync(keyboard.Original, ReleaseAsync, token);
                if (destination is { } slot)
                {
                    var hasReplay = mappings.Count > 0 ||
                        incoming.Any(item => item.Device == device);
                    await keyboard.ApplyAsync(slot, ct => hasReplay
                        ? service.RunMappingModeSessionAsync(device, ReplayAsync, ct, forWrite: true)
                        : Task.CompletedTask, token);
                }
            }
            else
            {
                await ReleaseAsync(token);
                if (destination is { } slot) await SelectProfileAsync(device, slot, token);
                await ReplayAsync(token);
            }
        }
        foreach (var (device, previousKeymaps, targetKeymaps) in keypadPlans)
        {
            _keypads.Add((device, previousKeymaps));
            if (service.HostMappingsPaused)
                service.RememberKeypadKeymaps(device, targetKeymaps);
            else
                await service.ReplaceKeypadMappingsAsync(
                    device, [], token, targetKeymaps).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    private Task WriteAsync(RazerHidDeviceConnection device, RazerHidButtonAssignment assignment,
        RazerKeyboardMappingTransaction? keyboard, CancellationToken token, RazerHidButtonAssignment? owned = null) =>
        service.RunExclusiveAsync(device, async ct =>
        {
            var current = await service.GetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode, ct);
            if ((owned is not null && !SameAssignment(current, owned)) || SameAssignment(current, assignment)) return;
            // Record before writing: a failed readback can follow a successful hardware write.
            if (keyboard is not null) keyboard.Record(assignment.ButtonId, assignment.Mode, current);
            else _undo.Add((device, current, null));
            await service.SetButtonAssignmentAsync(device, assignment.ButtonId, assignment.Mode,
                assignment.FunctionId, assignment.Data, ct);
        }, token);

    private static bool SameAssignment(RazerHidButtonAssignment first, RazerHidButtonAssignment second) =>
        first.FunctionId == second.FunctionId && first.Data.SequenceEqual(second.Data);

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

    internal void Commit()
    {
        foreach (var keyboard in _keyboards) keyboard.Commit();
        _keypads.Clear();
        _committed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_committed) return;
        List<Exception> errors = [];
        foreach (var keyboard in _keyboards.AsEnumerable().Reverse())
        {
            try { await keyboard.DisposeAsync(); }
            catch (Exception error) { errors.Add(error); }
        }
        _keyboards.Clear();
        foreach (var (device, previousKeymaps) in _keypads.AsEnumerable().Reverse())
        {
            try
            {
                if (service.HostMappingsPaused) service.RememberKeypadKeymaps(device, previousKeymaps);
                else if (previousKeymaps is not null)
                    await service.ReplaceKeypadMappingsAsync(
                        device, [], CancellationToken.None, previousKeymaps).ConfigureAwait(false);
                else service.RememberKeypadKeymaps(device, null);
            }
            catch (Exception error) { errors.Add(error); }
        }
        _keypads.Clear();
        var unavailableSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (device, previous) in _hostKeyboards.AsEnumerable().Reverse())
        {
            if (service.HostMappingsPaused) break;
            try { await service.SwapHostKeyboardAsync(device, previous, CancellationToken.None); }
            catch (Exception error) { errors.Add(error); }
        }
        _hostKeyboards.Clear();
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

    internal static bool ChangesBindings(ProfileDefinition previous, ProfileDefinition target, RazerHidDeviceConnection device) =>
        Bindings(previous, [device], enabledOnly: false).Count != 0 || Bindings(target, [device], enabledOnly: true).Count != 0;

    private static IReadOnlyCollection<Binding> Bindings(ProfileDefinition profile,
        IReadOnlyList<RazerHidDeviceConnection> connections, bool enabledOnly)
    {
        var seen = new Dictionary<(RazerHidDeviceConnection, byte, byte), Binding>();
        foreach (var macro in profile.Macros.Concat(profile.SystemMacros).Where(macro => !enabledOnly || macro.Enabled))
        foreach (var trigger in macro.AllTriggers)
        {
            var binding = trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
            if (binding is null || binding.HostKeyboard || RazerKeypadInputCatalog.UsesHostMapping(binding.ProductId) ||
                RazerLegacyMouseMappingCatalog.Find(binding.ProductId) is not null) continue;
            if (Find(binding, connections) is not { } device || Assignment(trigger.Input, binding) is not { } owned)
                continue;
            var key = (device, binding.ButtonId, binding.Layer);
            var original = new RazerHidButtonAssignment(binding.ButtonId, binding.Layer,
                binding.OriginalFunctionId, binding.OriginalData);
            if (!seen.TryAdd(key, new(device, owned, original)) && device.Definition.Category == DeviceCategory.Keyboard &&
                (!SameAssignment(seen[key].Owned, owned) || !SameAssignment(seen[key].Original, original)))
                throw new InvalidOperationException("Conflicting software bindings refer to the same keyboard key and layer.");
        }
        return seen.Values;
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
