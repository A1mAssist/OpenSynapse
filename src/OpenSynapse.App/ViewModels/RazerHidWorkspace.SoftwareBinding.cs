using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    internal Func<MacroSoftwareBinding, RazerKeyboardViewModel?>? FindMacroKeyboard { get; set; }

    internal async Task<SoftwareBindingRestoreTransaction?> BeginSoftwareBindingRestoreAsync(
        IReadOnlyList<MacroSoftwareBinding> bindings, CancellationToken cancellationToken)
    {
        if (_deviceService is null) return null;
        var undo = new List<Func<Task>>();
        async Task RollbackAsync()
        {
            var errors = new List<Exception>();
            foreach (var rollback in undo.AsEnumerable().Reverse())
            {
                try { await rollback().ConfigureAwait(true); }
                catch (Exception exception) { errors.Add(exception); }
            }
            if (errors.Count > 0) throw new AggregateException("Software binding restore rollback failed.", errors);
        }

        try
        {
            foreach (var binding in bindings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RazerKeyboardExtraKeyCatalog.KeyTableMacroIds(binding.ProductId).Contains(binding.ButtonId))
                {
                    var keyboard = FindMacroKeyboard?.Invoke(binding) ?? throw new InvalidOperationException("Macro keyboard is offline.");
                    await keyboard.RestoreMacroKeyAsync(binding, undo, cancellationToken);
                    continue;
                }
                var legacyMouse = RazerLegacyMouseMappingCatalog.Find(binding.ProductId) is not null;
                if (legacyMouse)
                {
                    RazerLegacyMouseMappingProtocol.ForProduct(binding.ProductId).ValidateInput(binding.ButtonId, binding.Layer);
                    if (string.IsNullOrWhiteSpace(binding.InstanceId))
                        throw new ArgumentException("A legacy mouse binding must identify its device instance.", nameof(bindings));
                }
                var connection = FindBindingConnection(binding) ?? throw new InvalidOperationException(
                    "The software binding does not identify one connected device.");
                var profile = GetDeviceProfileDefinition(connection);
                if (binding.HostKeyboard)
                {
                    var edited = _getActiveProfile();
                    await RazerHostKeyboardTransport.RestoreBindingAsync(_deviceService, connection, edited,
                        binding, undo, cancellationToken, ReferenceEquals(edited, profile));
                    continue;
                }
                if (!legacyMouse && !RazerKeypadInputCatalog.UsesHostMapping(binding.ProductId))
                {
                    if (connection.Definition.Category != DeviceCategory.Mouse)
                        throw new ArgumentException("Expected a mouse or host-mapped binding.", nameof(bindings));
                    await RestoreMouseBindingAsync(_deviceService, connection, profile, binding, undo, cancellationToken)
                        .ConfigureAwait(true);
                    continue;
                }
                var previousAssignment = await _deviceService.GetButtonAssignmentAsync(
                    connection, binding.ButtonId, binding.Layer, cancellationToken).ConfigureAwait(true);
                var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
                var excluded = ProfileDeviceBindings.IsExcluded(profile, key);
                var created = !profile.Devices.TryGetValue(key, out var settings);
                settings ??= new DeviceProfileSettings();
                var previousMappings = legacyMouse ? settings.Viper.ButtonMappings : settings.Keyboard.ButtonMappings;
                var resolved = ProfileResolver.Resolve(
                    GetDeviceProfileDocument(connection),
                    connection.ToDescriptor(),
                    _currentPowerSource());
                var mappings = (previousMappings ?? (legacyMouse ? resolved.Viper.ButtonMappings : resolved.Keyboard.ButtonMappings) ?? [])
                    .Where(item => item.ButtonId != binding.ButtonId || (item.Mode ?? 0) != binding.Layer)
                    .Select(item => item.Clone()).ToList();
                if (!legacyMouse || binding.OriginalFunctionId != RazerLegacyMouseMappingProtocol.PreservedNativeFunction)
                    mappings.Add(new ButtonMappingProfile
                {
                    ButtonId = binding.ButtonId, Mode = binding.Layer,
                    FunctionId = binding.OriginalFunctionId, FunctionData = binding.OriginalData.ToList(),
                });
                undo.Add(async () =>
                {
                    if (legacyMouse) settings.Viper.ButtonMappings = previousMappings;
                    else settings.Keyboard.ButtonMappings = previousMappings;
                    if (created && ReferenceEquals(profile.Devices.GetValueOrDefault(key), settings))
                        profile.Devices.Remove(key);
                    await _deviceService.SetButtonAssignmentAsync(connection, binding.ButtonId, binding.Layer,
                        previousAssignment.FunctionId, previousAssignment.Data, CancellationToken.None).ConfigureAwait(true);
                });
                await _deviceService.SetButtonAssignmentAsync(connection, binding.ButtonId, binding.Layer,
                    binding.OriginalFunctionId, binding.OriginalData, cancellationToken).ConfigureAwait(true);
                if (legacyMouse) settings.Viper.ButtonMappings = mappings;
                else settings.Keyboard.ButtonMappings = mappings;
                if (created && !excluded) profile.Devices[key] = settings;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new SoftwareBindingRestoreTransaction(RollbackAsync);
        }
        catch (Exception exception)
        {
            await RollbackAsync().ConfigureAwait(true);
            if (exception is OperationCanceledException) throw;
            _diagnosticLog.TryWrite("mapping", $"software binding restore failed: {exception.Message}");
            return null;
        }
    }

    private RazerHidDeviceConnection? FindBindingConnection(MacroSoftwareBinding binding)
    {
        var isNaga = RazerNagaSideButtonResolver.IsNagaProduct(binding.ProductId, null);
        var candidates = CurrentConnections.Where(candidate => candidate.IsReady &&
            (isNaga ? RazerNagaSideButtons.MatchesDevice(binding.ProductId, binding.InstanceId,
                candidate.Definition.ProductId, candidate.InstanceId) :
            candidate.Definition.ProductId == binding.ProductId &&
            (string.IsNullOrWhiteSpace(binding.InstanceId) ||
             StringComparer.OrdinalIgnoreCase.Equals(candidate.InstanceId, binding.InstanceId)))).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static async Task RestoreMouseBindingAsync(RazerHidDeviceService service,
        RazerHidDeviceConnection connection, ProfileDefinition profile, MacroSoftwareBinding binding,
        List<Func<Task>> undo, CancellationToken token)
    {
        var product = connection.Definition.ProductId;
        var button = binding.ButtonId;
        var layer = binding.Layer;
        var input = RazerMouseMacroTriggerResolver.Resolve(product, button,
            RazerNagaSideButtonResolver.IsNagaProduct(product, connection.Definition.DisplayName));
        if (input is null || layer > 1)
            throw new InvalidOperationException("Unknown mouse binding source or layer.");

        // Match the exact action the mapping page used to route this physical
        // button to the hook. A manual edit made since binding owns the key now.
        var owned = input.Kind == MacroInputKind.NagaSideButton
            ? RazerMappingDefaults.Get(product, false, button, 0) is { FunctionId: RazerHidMappingFunctions.KeyCode } native
                ? native : throw new InvalidOperationException("Unknown Naga side-button assignment.")
            : RazerSoftwareMacroAssignmentPolicy.NeedsOff(input)
                ? new RazerHidButtonAssignment(button, layer, RazerHidMappingFunctions.Off, [])
                : new RazerHidButtonAssignment(button, layer, RazerHidMappingFunctions.ButtonCode,
                    [RazerSoftwareMacroAssignmentPolicy.SelfMappingButtonCode(input, button)]);
        var data = RazerHidMappingActions.NormalizeKeyData(binding.OriginalFunctionId, binding.OriginalData, product);
        var original = new RazerHidButtonAssignment(button, layer, binding.OriginalFunctionId,
            RazerHidMappingProtocol.NormalizeButtonData(binding.OriginalFunctionId, data));
        static bool Same(RazerHidButtonAssignment a, RazerHidButtonAssignment b) =>
            a.FunctionId == b.FunctionId && a.Data.SequenceEqual(b.Data);

        var final = await service.RunExclusiveAsync(connection, async ct =>
        {
            var before = await service.GetButtonAssignmentAsync(connection, button, layer, ct);
            if (before.ButtonId != button || before.Mode != layer)
                throw new InvalidDataException("The mouse returned a different button or layer.");
            if (!Same(before, owned) || Same(before, original)) return before;

            // A write can reach the mouse before its verification fails. Record
            // the live value first, including the assignment whose write fails.
            var verified = false;
            undo.Add(() => service.RunExclusiveAsync(connection, async restoreToken =>
            {
                if (verified && !Same(await service.GetButtonAssignmentAsync(connection, button, layer, restoreToken), original))
                    return;
                await service.SetButtonAssignmentAsync(connection, button, layer, before.FunctionId, before.Data, restoreToken);
            }, CancellationToken.None));
            await service.SetButtonAssignmentAsync(connection, button, layer, original.FunctionId, original.Data, ct);
            verified = true;
            return original;
        }, token).ConfigureAwait(true);

        // Patch existing snapshots only. A new one-row table would make capture
        // treat an otherwise unsaved layer as already complete.
        var descriptor = connection.ToDescriptor();
        UpdateSnapshot(ProfileResolver.GetDeviceKey(descriptor));
        if (binding.ProductId != product)
            UpdateSnapshot(ProfileResolver.GetDeviceKey(descriptor with { ProductId = binding.ProductId }));

        void UpdateSnapshot(string key)
        {
            if (profile.Devices.GetValueOrDefault(key)?.Viper.ButtonMappings is not { } rows) return;
            var index = rows.FindIndex(row => row.ButtonId == button && (row.Mode ?? 0) == layer);
            if (index < 0) return;
            var previous = rows[index];
            if (previous.FunctionId == final.FunctionId && (previous.FunctionData ?? []).SequenceEqual(final.Data)) return;
            var replacement = RazerHidMappingActions.ToProfileMapping(button, layer, final.FunctionId, final.Data,
                RazerHidMappingActions.Decode(final.FunctionId, final.Data));
            undo.Add(() =>
            {
                var current = rows.IndexOf(replacement);
                if (current >= 0) rows[current] = previous;
                return Task.CompletedTask;
            });
            rows[index] = replacement;
        }
    }

    internal async Task<bool> RestoreSoftwareMacroBindingAsync(
        MacroSoftwareBinding binding,
        CancellationToken cancellationToken)
    {
        if (binding.HostKeyboard || RazerKeypadInputCatalog.UsesHostMapping(binding.ProductId) ||
            RazerLegacyMouseMappingCatalog.Find(binding.ProductId) is not null)
        {
            await using var transaction = await BeginSoftwareBindingRestoreAsync([binding], cancellationToken);
            if (transaction is null) return false;
            transaction.Commit();
            return true;
        }
        if (_deviceService is null)
        {
            _diagnosticLog.TryWrite("mapping", $"software binding restore skipped: no device service (pid=0x{binding.ProductId:X4})");
            return false;
        }

        if (FindBindingConnection(binding) is not { } connection)
        {
            _diagnosticLog.TryWrite("mapping", $"software binding restore skipped: pid=0x{binding.ProductId:X4} is offline");
            return false;
        }

        try
        {
            await _deviceService.SetButtonAssignmentAsync(
                connection,
                binding.ButtonId,
                binding.Layer,
                binding.OriginalFunctionId,
                binding.OriginalData,
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite(
                "mapping",
                $"software binding restore failed: {exception.Message}");
            return false;
        }
    }
}
