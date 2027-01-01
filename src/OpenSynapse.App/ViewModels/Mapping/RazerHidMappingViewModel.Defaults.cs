using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private bool _restoringDefaults;

    private RazerHidButtonAssignment? FactoryAssignment(byte id, byte mode) =>
        UsesHostKeyboard ? RazerHostKeyboardCatalog.DefaultAssignment(_productId, id, mode)
        : UsesLegacyMouseSoftwareMapping && _catalog is RazerLegacyMouseMappingActionCatalog legacy
            ? legacy.DefaultAssignment(id, mode)
            : RazerMappingDefaults.Get(_productId, _deviceKind == RazerMappingDeviceKind.Keyboard, id, mode);

    // Compare the actual assignment, not its localized label or a lossy decode/re-encode.
    private bool IsCustomKey(byte id, byte mode, byte function, IReadOnlyList<byte> data)
    {
        if (MacroSlotOf(function, data) is not null) return true;
        if (_deviceKind != RazerMappingDeviceKind.Keyboard || FactoryAssignment(id, mode) is not { } native) return false;
        if (native.FunctionId != function) return true;
        return !native.Data.SequenceEqual(data) &&
            !native.Data.SequenceEqual(RazerHidMappingActions.NormalizeKeyData(function, data, _productId));
    }

    public string RestoreDefaultsHint => AppStrings.Text("RazerMappingRestoreDefaultsHint");
    internal string RestoreDefaultsConfirmation => AppStrings.Text(UsesHostMappingTransaction
        ? "SoftwareMappingRestoreDefaultsConfirmBody" : "RazerMappingRestoreDefaultsConfirmBody");

    // A macro can outlive a hardware reset. Releasing it later must reveal the
    // factory action, not the custom assignment that preceded the reset.
    private void UpdateBindingDefaults(IReadOnlyDictionary<byte, RazerMappingAssignment> defaults,
        Dictionary<MacroSoftwareBinding, (byte Function, List<byte> Data)> undo)
    {
        foreach (var macro in _localMacros.Concat(_systemMacros))
        foreach (var trigger in macro.AllTriggers)
        {
            if (trigger.HyperShiftLayer != (Mode == 1) || trigger.Modifiers != MacroModifierKeys.None ||
                !string.IsNullOrEmpty(trigger.DeviceId)) continue;
            Update(trigger.SoftwareBinding);
            if (ReferenceEquals(trigger, macro.Trigger)) Update(macro.SoftwareBinding);

            void Update(MacroSoftwareBinding? binding)
            {
                if (binding is null || binding.Layer != Mode ||
                    !defaults.TryGetValue(binding.ButtonId, out var native) ||
                    !BindingBelongsToDevice(binding) ||
                    ResolveSoftwareTrigger(binding.ButtonId) is not { } input || !trigger.Input.Matches(input) ||
                    binding.OriginalFunctionId == native.FunctionId && binding.OriginalData.SequenceEqual(native.Data)) return;
                undo.TryAdd(binding, (binding.OriginalFunctionId, binding.OriginalData));
                binding.OriginalFunctionId = native.FunctionId;
                binding.OriginalData = native.Data.ToList();
            }
        }
    }

    private RazerMappingAssignment DefaultWithSoftwareBinding(byte buttonId, RazerMappingAssignment native,
        RazerMappingAssignment current)
    {
        // Reset only the device table. A private key must stay Off while the
        // host handles it, and a wheel/side pad must keep reporting its input.
        if (ResolveSoftwareTrigger(buttonId) is not { } input ||
            !RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input) ||
            !RazerSoftwareMacroAssignmentPolicy.CanAssign(input, _productId))
            return native;

        foreach (var macro in _localMacros.Concat(_systemMacros))
        {
            var trigger = RazerSoftwareMacroTriggerMatcher.FindTrigger(macro, input, Mode == 1, buttonId);
            if (trigger is null) continue;
            if (!macro.Enabled)
            {
                // Re-enabling a paused macro does not rewrite the hardware. Preserve
                // an existing suppression only for the key that owns the backup.
                var binding = trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
                if (current.FunctionId != RazerHidMappingFunctions.Off || !RazerSoftwareMacroAssignmentPolicy.NeedsOff(input) ||
                    binding?.ButtonId != buttonId || !BindingBelongsToDevice(binding)) continue;
            }
            var (functionId, data) = BindingAssignment(input, buttonId);
            return new RazerMappingAssignment(functionId, data);
        }
        return native;
    }

    /// <summary>Restore only this page's loaded rows in the selected layer and active device profile.</summary>
    public async Task RestoreDefaultsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRestoreDefaults) return;
        var defaults = new Dictionary<byte, RazerMappingAssignment>();
        var unavailable = new List<string>();
        foreach (var row in Rows)
        {
            if (IsFixedSideKey(_productId, row.ButtonId) || IsReservedKeyboardKey(row.ButtonId, Mode)) continue;
            var assignment = FactoryAssignment(row.ButtonId, Mode);
            if (!row.IsAssignmentReadable || assignment is null)
                unavailable.Add(row.ButtonName);
            else
                defaults.Add(row.ButtonId, new(assignment.FunctionId, assignment.Data));
        }
        if (unavailable.Count > 0)
        {
            StatusText = string.Empty;
            ErrorText = AppStrings.FormatText("RazerMappingDefaultsUnavailable", string.Join(", ", unavailable));
            return;
        }

        // Hold the selected layer while the transport enters its mapping mode.
        _restoringDefaults = true;
        IsBusy = true;
        try
        {
            await ApplyCoreAsync(cancellationToken, defaults).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping defaults session failed: {exception}");
        }
        finally
        {
            _restoringDefaults = false;
            IsBusy = false;
        }
    }
}
