using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<MacroDefinition> _systemMacros = [];

    internal void RefreshOnboardProfiles(IReadOnlyList<RazerOnboardProfileOption> choices)
    {
        if (IsJoroFn) OnPropertyChanged(nameof(HyperShiftSoftwareUnavailableText));
        foreach (var row in Rows)
        {
            row.SetOnboardProfileChoices(choices);
        }
    }

    private async Task RefreshMacroContextAsync(CancellationToken cancellationToken)
    {
        var previousMacros = _localMacros;
        _localMacros = _localMacroProvider?.Invoke().ToArray() ?? [];
        _systemMacros = _systemMacroProvider?.Invoke() ?? [];
        var softwareProfiles = _softwareProfileProvider?.Invoke() ?? [];
        var onboardProfiles = _onboardProfileProvider?.Invoke() ?? [];
        _localMacroOptions = _localMacros
            .Select((macro, index) => new RazerHidMacroOption(
                (byte)Math.Min(index + 1, byte.MaxValue),
                string.IsNullOrWhiteSpace(macro.Name) ? macro.Id : macro.Name))
            .ToArray();
        foreach (var row in Rows)
        {
            row.SetOnboardProfileChoices(onboardProfiles);
            row.RefreshSoftwareProfiles(softwareProfiles);
            if (row.Group == RazerHidMappingGroup.SoftwareProfile &&
                StringComparer.Ordinal.Equals(row.SoftwareProfile, ProfileSwitchActionCatalog.TargetOf(row.SoftwareMacroId)) &&
                ResolveSoftwareTrigger(row.ButtonId) is { } input &&
                FindProfileSwitchMacro(input, LayerIndex == 1, row.ButtonId) is { } profileSwitch &&
                ProfileSwitchActionCatalog.TargetOf(profileSwitch.Id) is { } target)
            {
                row.UseSoftwareProfile(target);
                row.SoftwareMacroId = profileSwitch.Id;
            }
            else if (row.Group == RazerHidMappingGroup.SoftwareProfileNavigation &&
                     row.SoftwareNavigation is { } shownNavigation &&
                     ProfileSwitchActionCatalog.NavigationOf(row.SoftwareMacroId) == shownNavigation &&
                     ResolveSoftwareTrigger(row.ButtonId) is { } navigationInput &&
                     FindProfileSwitchMacro(navigationInput, LayerIndex == 1, row.ButtonId) is { } navigationSwitch &&
                     ProfileSwitchActionCatalog.NavigationOf(navigationSwitch.Id) is { } storedNavigation &&
                     storedNavigation == shownNavigation)
            {
                row.UseSoftwareNavigation(storedNavigation);
                row.SoftwareMacroId = navigationSwitch.Id;
            }
            var selectedId = row.Group == RazerHidMappingGroup.Macro &&
                row.OptionIndex >= 0 && row.OptionIndex < previousMacros.Count
                    ? previousMacros[row.OptionIndex].Id
                    : null;
            row.RefreshMacroOptions(
                _localMacroOptions,
                selectedId is null ? -1 : LocalMacroIndex(selectedId),
                row.SoftwareMacroId is { } loadedId ? LocalMacroIndex(loadedId) : -1);
            SyncSoftwareMacroBehavior(row);
            UpdateMacroValidation(row);
            UpdateMacroSlotWarning(row);
        }
        _slotChoices = [];
        _freeSlots = [];
        _macrosAvailable = false;
        _onboardWritable = false;
        _slotLocalMacroIds = [];
        if (_macroServiceFactory is null || _localMacros.Count == 0)
        {
            return;
        }

        try
        {
            var service = _macroServiceFactory();
            var storage = await service.ProbeStorageAsync(cancellationToken).ConfigureAwait(true);
            if (storage is null)
            {
                return;
            }

            var slots = await service.ReadSlotInfosAsync(cancellationToken).ConfigureAwait(true);
            _slotChoices = slots
                .Select(slot => new RazerHidMacroOption(slot.Id, DescribeSlot(slot)))
                .ToArray();
            _freeSlots = RazerOnboardMacroSlots.FindFreeSlots(
                storage.MaxId,
                slots.Select(slot => slot.Id).ToArray());
            _macrosAvailable = true;
            _onboardWritable = _canWrite && _canWriteOnboardMacros;
            foreach (var slot in slots)
            {
                if (slot.NameInfo is not { Guid: var guid } || guid == Guid.Empty)
                {
                    continue;
                }

                var local = _localMacros.FirstOrDefault(
                    macro => MacroGuid(macro.Id) == guid);
                if (local is not null)
                {
                    _slotLocalMacroIds[slot.Id] = local.Id;
                }
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _log?.Invoke($"onboard macro slots unavailable: {exception.Message}");
        }
    }

    private string DescribeSlot(RazerOnboardMacroSlotInfo slot)
    {
        var nameInfo = slot.NameInfo;
        var local = nameInfo is { Guid: var guid } && guid != Guid.Empty
            ? _localMacros.FirstOrDefault(macro => MacroGuid(macro.Id) == guid)
            : null;
        if (local is not null)
        {
            return string.IsNullOrWhiteSpace(local.Name) ? local.Id : local.Name;
        }

        return string.IsNullOrWhiteSpace(nameInfo?.Name)
            ? AppStrings.FormatText("RazerMappingMacroSlot", slot.Id)
            : nameInfo.Name;
    }

    private IReadOnlyList<RazerMacroSlotOption> FreeSlotChoices() =>
        _freeSlots
            .Select(id => new RazerMacroSlotOption(id, SlotName(id)))
            .ToArray();

    private string SlotName(byte id) =>
        _slotChoices.FirstOrDefault(slot => slot.Id == id)?.Name ??
        AppStrings.FormatText("RazerMappingMacroSlot", id);

    private static Guid MacroGuid(string id)
    {
        if (Guid.TryParse(id, out var guid) && guid != Guid.Empty)
        {
            return guid;
        }

        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(id)).AsSpan(0, 16));
    }

    private int LocalMacroIndex(string macroId)
    {
        for (var index = 0; index < _localMacros.Count; index++)
        {
            if (StringComparer.Ordinal.Equals(_localMacros[index].Id, macroId))
            {
                return index;
            }
        }

        return -1;
    }

    private async Task WriteMacroToSlotAsync(
        byte slot,
        MacroDefinition macro,
        CancellationToken cancellationToken)
    {
        if (_slotLocalMacroIds.TryGetValue(slot, out var existingMacroId) &&
            StringComparer.Ordinal.Equals(existingMacroId, macro.Id))
        {
            return;
        }

        if (_macroServiceFactory is null)
        {
            throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroUnavailable"));
        }

        var items = OnboardMacroTranslation.FromSteps(macro.Steps);
        if (items.Count == 0)
        {
            throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroEmpty"));
        }

        var guid = MacroGuid(macro.Id);
        var encoded = RazerOnboardMacroCodec.Encode(items);
        var hash = Convert.ToHexString(SHA256.HashData(encoded));
        var name = new RazerOnboardMacroName(
            guid,
            items.Count,
            string.IsNullOrWhiteSpace(macro.Name) ? macro.Id : macro.Name,
            [],
            DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            hash[..32]);
        await _macroServiceFactory().WriteAsync(slot, items, name, cancellationToken)
            .ConfigureAwait(true);

        var slotName = new RazerHidMacroOption(slot, name.Name);
        _slotChoices = _slotChoices
            .Where(choice => choice.Id != slot)
            .Append(slotName)
            .OrderBy(choice => choice.Id)
            .ToArray();
        _freeSlots = _freeSlots.Where(id => id != slot).ToArray();
        _slotLocalMacroIds[slot] = macro.Id;
        OnPropertyChanged(nameof(SupportsMacros));
    }

    private static byte? MacroSlotOf(byte functionId, IReadOnlyList<byte> data)
    {
        if (functionId is not (RazerHidMappingFunctions.MacroTypeI or
            RazerHidMappingFunctions.MacroTypeII or
            RazerHidMappingFunctions.MacroTypeIII or
            RazerHidMappingFunctions.MacroTypeIV) ||
            data.Count < 2)
        {
            return null;
        }

        var slot = (data[0] << 8) | data[1];
        return slot is > 0 and <= byte.MaxValue ? (byte)slot : null;
    }

    private string DescribeAssignment(byte functionId, IReadOnlyList<byte> data)
    {
        if (functionId is not (RazerHidMappingFunctions.MacroTypeI or
            RazerHidMappingFunctions.MacroTypeII or
            RazerHidMappingFunctions.MacroTypeIII or
            RazerHidMappingFunctions.MacroTypeIV) ||
            data.Count < 2)
        {
            return RazerMappingActionNames.Localize(_catalog.Describe(functionId, data, _slotChoices));
        }

        var slot = (data[0] << 8) | data[1];
        var name = _slotChoices.FirstOrDefault(choice => choice.Id == slot)?.Name ??
            AppStrings.FormatText("RazerMappingMacroSlot", slot);
        return functionId switch
        {
            RazerHidMappingFunctions.MacroTypeI when data.Count >= 3 && data[2] > 1 =>
                AppStrings.FormatText("RazerMappingMacroCurrentRepeat", name, data[2]),
            RazerHidMappingFunctions.MacroTypeI =>
                AppStrings.FormatText("RazerMappingMacroCurrentOnce", name),
            RazerHidMappingFunctions.MacroTypeII =>
                AppStrings.FormatText("RazerMappingMacroCurrentHold", name),
            RazerHidMappingFunctions.MacroTypeIII =>
                AppStrings.FormatText("RazerMappingMacroCurrentToggle", name),
            _ => AppStrings.FormatText("RazerMappingMacroCurrentSequence", name),
        };
    }

    private bool UpdateMacroValidation(RazerHidMappingRowViewModel row)
    {
        if (row.Group != RazerHidMappingGroup.Macro)
        {
            row.SetMacroValidation(string.Empty);
            return true;
        }

        if (row.OptionIndex < 0 || row.OptionIndex >= _localMacros.Count)
        {
            row.SetMacroValidation(AppStrings.Text("RazerMappingMacroSelectionMissing"));
            return false;
        }

        var macro = _localMacros[row.OptionIndex];
        if (row.MacroTarget == MacroExecutionTarget.Software && !macro.Enabled)
        {
            row.SetMacroValidation(AppStrings.FormatText("RazerMappingMacroDisabled", macro.Name));
            return false;
        }
        if (macro.Steps.Count == 0)
        {
            row.SetMacroValidation(AppStrings.Text("MacroEmpty"));
            return false;
        }
        if (row.MacroTarget != MacroExecutionTarget.Onboard || !_onboardWritable)
        {
            row.SetMacroValidation(string.Empty);
            return true;
        }

        try
        {
            OnboardMacroTranslation.FromSteps(macro.Steps);
            row.SetMacroValidation(string.Empty);
            return true;
        }
        catch (OnboardMacroUnsupportedException exception)
        {
            row.SetMacroValidation(AppStrings.FormatText(
                row.CanUseSoftwareMacro
                    ? "RazerMappingMacroUnsupportedSoftware"
                    : "RazerMappingMacroUnsupported",
                exception.StepIndex,
                exception.Reason));
            return false;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException)
        {
            row.SetMacroValidation(exception.Message);
            return false;
        }
    }

    private void UpdateMacroSlotWarning(RazerHidMappingRowViewModel row)
    {
        if (row.Group == RazerHidMappingGroup.MouseButton &&
            PreviewHostRemap(row) is { Outcome: HostRemapOutcome.HostInject })
        {
            row.SetMacroSlotWarning(AppStrings.Text("RazerMappingHostRemapHint"));
            return;
        }

        if (row.Group != RazerHidMappingGroup.Macro ||
            row.MacroTarget != MacroExecutionTarget.Onboard ||
            row.OptionIndex < 0 || row.OptionIndex >= _localMacros.Count ||
            row.SelectedMacroSlotId == 0 ||
            !_slotLocalMacroIds.TryGetValue(row.SelectedMacroSlotId, out var existingMacroId) ||
            StringComparer.Ordinal.Equals(existingMacroId, _localMacros[row.OptionIndex].Id))
        {
            row.SetMacroSlotWarning(string.Empty);
            return;
        }

        row.SetMacroSlotWarning(AppStrings.Text("RazerMappingMacroSlotOverwrite"));
    }

    internal event Action? KeyboardAssignmentChanged;

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!IsBusy && (_deviceKind == RazerMappingDeviceKind.Keyboard || KeyboardLayout is not null) &&
            args.PropertyName == nameof(RazerHidMappingRowViewModel.SelectedActionText) &&
            sender is RazerHidMappingRowViewModel key)
        {
            key.CustomDraft = !key.CanApply ? null
                : key.Group == RazerHidMappingGroup.Macro || IsBuiltInAction(key) ? true
                : key.CreateAction() is { } action ? IsCustomKey(key.ButtonId, Mode, action.FunctionId, action.Data) : null;
            KeyboardAssignmentChanged?.Invoke();
        }

        if ((IsJoroFn || HasDedicatedMacroKeys) && !IsBusy && sender is RazerHidMappingRowViewModel edited &&
            args.PropertyName is (nameof(RazerHidMappingRowViewModel.SelectedActionText) or
                nameof(RazerHidMappingRowViewModel.SoftwareTriggerModeIndex) or
                nameof(RazerHidMappingRowViewModel.ExecutionModeIndex) or
                nameof(RazerHidMappingRowViewModel.ExecutionRepeatCount) or
                nameof(RazerHidMappingRowViewModel.SelectedMacroSlotIndex)) && _editedKeys.Add(edited.ButtonId))
            OnPropertyChanged(nameof(CanApply));

        if (args.PropertyName is nameof(RazerHidMappingRowViewModel.GroupIndex) or
            nameof(RazerHidMappingRowViewModel.MacroSlots) or
            nameof(RazerHidMappingRowViewModel.OptionIndex) or
            nameof(RazerHidMappingRowViewModel.MacroTargetIndex) or
            nameof(RazerHidMappingRowViewModel.SelectedMacroSlotIndex))
        {
            if (sender is RazerHidMappingRowViewModel row)
            {
                SyncSoftwareMacroBehavior(row);
                UpdateMacroValidation(row);
                UpdateMacroSlotWarning(row);
            }

            OnPropertyChanged(nameof(CanApply));
        }
    }

    private void SyncSoftwareMacroBehavior(RazerHidMappingRowViewModel row)
    {
        if (row.Group != RazerHidMappingGroup.Macro || row.MacroTarget != MacroExecutionTarget.Software ||
            row.OptionIndex < 0 || row.OptionIndex >= _localMacros.Count) return;
        // Refreshing options at save time raises OptionIndex even when the user only changed playback.
        if (IsBusy && _editedKeys.Contains(row.ButtonId) && row.HasSoftwareModeChanges) return;
        var macro = _localMacros[row.OptionIndex];
        var input = ResolveSoftwareTrigger(row.ButtonId);
        var trigger = (input is null ? null : macro.FindTrigger(input, LayerIndex == 1)) ?? macro.Trigger;
        // Existing keys keep their behavior until the user changes it on the macro page.
        row.SoftwareTriggerModeIndex = RazerHidMappingRowViewModel.IndexOf(trigger?.Mode ?? macro.DefaultTriggerMode);
        row.ExecutionModeIndex = (int)macro.EffectivePlaybackMode(trigger);
        row.ExecutionRepeatCount = macro.EffectiveRepeatCount(trigger);
        row.MarkSoftwareModeLoaded();
    }
}
