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
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply) return;
        try
        {
            await ApplyCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            if (UsesHostMappingTransaction)
            {
                SetLoadError(ErrorText);
            }
            _log?.Invoke($"mapping apply session failed: {exception}");
        }
    }

    private async Task ApplyCoreAsync(CancellationToken cancellationToken = default,
        IReadOnlyDictionary<byte, RazerMappingAssignment>? defaults = null)
    {
        if (defaults is null && !CanApply) return;
        var applied = 0;
        ClearedSoftwareTrigger[] clears = [];
        var backups = new List<AssignmentBackup>();
        var previousRows = Rows.Select(row => (Row: row, row.SoftwareMacroId, row.LoadedOptionIndex, row.CurrentActionText)).ToArray();
        _softwareWrites.Clear();
        _softwareSnapshots.Clear();
        var keypadMutationStarted = false;
        var keypadSaved = false;
        var persistMappings = false;
        var succeeded = false;
        List<string> skipped = [];
        try
        {
            IsMappingOperationActive = true;
            IsBusy = true;
            ErrorText = string.Empty;
            StatusText = string.Empty;
            // The macro library can change while the mapping page stays open;
            // resolve rows against the list that exists right now.
            await RefreshMacroContextAsync(cancellationToken).ConfigureAwait(true);
            if (defaults is null && RazerLegacyMouseMappingCatalog.Find(_productId) is { } legacyMouse && Rows.Any(row => row.CanApply &&
                row.Group == RazerHidMappingGroup.DpiClutch &&
                (!_catalog.SupportsGroup(RazerHidMappingGroup.DpiClutch) || row.DpiClutchX > legacyMouse.MaximumDpi ||
                 row.DpiClutchY > legacyMouse.MaximumDpi)))
                throw new NotSupportedException(AppStrings.FormatText("LegacyMouseMappingDpiClutchLimit",
                    legacyMouse.Name, legacyMouse.MaximumDpi));
            // Firmware 101 cycles apps instead of opening Task View, so a Win+Tab
            // chord is saved as the software shortcut that actually sends Win+Tab.
            foreach (var row in Rows.Where(row => defaults is null && row.IsWindowsTabChord))
            {
                row.UseSoftwareShortcut("cycle-apps");
            }

            // Mouse write sessions can enter driver mode before invoking their callback.
            var deviceScopedInput = defaults is null ? Rows.Where(row => row.CanApply &&
                    (row.Group == RazerHidMappingGroup.Macro && row.MacroTarget == MacroExecutionTarget.Software ||
                     IsBuiltInAction(row) && !UsesFirmwareShortcut(row) ||
                     PreviewHostRemap(row).Outcome == HostRemapOutcome.HostInject))
                .Select(row => ResolveSoftwareTrigger(row.ButtonId))
                .FirstOrDefault(input => input is not null &&
                    (UsesLegacyMouseSoftwareMapping || input.Kind == MacroInputKind.NagaSideButton)) : null;
            if (deviceScopedInput is not null)
                await EnsureSoftwareMappingReadyAsync(deviceScopedInput, cancellationToken).ConfigureAwait(true);

            await _transport.RunInMappingModeAsync(async _ =>
            {
            var invalidMacro = Rows.FirstOrDefault(row => defaults is null &&
                row.Group == RazerHidMappingGroup.Macro && row.HasMacroError);
            if (invalidMacro is not null)
            {
                throw new InvalidOperationException(invalidMacro.MacroErrorText);
            }

            var pending = defaults is not null ? Rows.ToArray() : Rows.Where(row =>
                row.CanApply &&
                (_canWrite ||
                 row.Group == RazerHidMappingGroup.Macro &&
                 row.MacroTarget == MacroExecutionTarget.Software ||
                 IsBuiltInAction(row))).ToArray();
            var onboardRows = pending
                .Where(row => defaults is null && row.Group == RazerHidMappingGroup.Macro &&
                              row.MacroTarget == MacroExecutionTarget.Onboard)
                .ToArray();
            var softwareRows = pending
                .Where(row => defaults is null && row.Group == RazerHidMappingGroup.Macro &&
                              row.MacroTarget == MacroExecutionTarget.Software)
                .ToArray();
            var softwareModeRows = SoftwareModeRows(softwareRows);
            var shortcutRows = pending
                .Where(row => defaults is null && IsBuiltInAction(row))
                .ToArray();
            // A preset that is a plain Ctrl/Alt chord goes to the firmware on a
            // mouse; only the Win chords and software profiles need the host.
            var firmwareShortcutRows = shortcutRows.Where(UsesFirmwareShortcut).ToHashSet();
            var softwareShortcutRows = shortcutRows
                .Where(row => !firmwareShortcutRows.Contains(row))
                .ToArray();
            var assignmentRows = defaults is not null ? pending : pending
                .Where(row => !row.IsHostOnly &&
                              (row.Group != RazerHidMappingGroup.Macro ||
                               row.MacroTarget == MacroExecutionTarget.Onboard) &&
                              (!IsBuiltInAction(row) || firmwareShortcutRows.Contains(row)))
                .ToArray();
            // A target key that already runs a host trigger must keep that trigger;
            // the source key is rewritten to call the target's native function once.
            var hostRemapPlans = defaults is null ? BuildHostRemapPlans(assignmentRows) : [];
            var hostOnlyOffRows = pending
                .Where(row => defaults is null && row.IsHostOnly && row.Group == RazerHidMappingGroup.Off)
                .ToArray();
            // A row the user configured but cannot write must say so; otherwise the
            // saved count silently comes up short and looks like a partial save.
            skipped = Rows
                .Where(row => row.Group != RazerHidMappingGroup.Keep && !pending.Contains(row))
                .Select(row => $"{row.ButtonName}: {SkipReason(row)}")
                .ToList();

            var duplicate = onboardRows
                .GroupBy(row => row.SelectedMacroSlotId)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null)
            {
                throw new InvalidOperationException(AppStrings.FormatText(
                    "RazerMappingMacroDuplicateSlot", duplicate.Key));
            }

            foreach (var row in onboardRows)
            {
                if (!_onboardWritable)
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroOnboardUnavailable"));
                }

                var slot = row.SelectedMacroSlotId;
                if (!_freeSlots.Contains(slot) && slot != row.AssignedMacroSlot)
                {
                    throw new InvalidOperationException(AppStrings.FormatText(
                        "RazerMappingMacroSlotInUse", slot));
                }

                if (row.OptionIndex < 0 || row.OptionIndex >= _localMacros.Count)
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroSelectionMissing"));
                }

                if (!UpdateMacroValidation(row))
                {
                    throw new InvalidOperationException(row.MacroErrorText);
                }
            }

            foreach (var row in softwareRows)
            {
                if (_softwareTriggerBinder is null ||
                    _softwareTriggerResolver?.Invoke(row.ButtonId) is not { } input ||
                    !RazerSoftwareMacroAssignmentPolicy.CanAssign(input, _productId))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroSoftwareUnavailable"));
                }

                var macro = ResolveSoftwareMacro(row);
                if (macro is null)
                {
                    _log?.Invoke(
                        $"software row has no macro: button=0x{row.ButtonId:X2} " +
                        $"option={row.OptionIndex} loaded={row.LoadedOptionIndex} " +
                        $"bound={row.SoftwareMacroId}");
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroDeleted"));
                }

                if (row.OptionIndex < 0)
                {
                    row.OptionIndex = LocalMacroIndex(macro.Id);
                }

                if (ValidateSoftwareMacro(macro, row.ExecutionMode) is { } error)
                {
                    throw new InvalidOperationException(error);
                }
            }

            clears = defaults is null ? SoftwareTriggersToClear(pending) : DefaultSoftwareTriggersToClear(pending);
            if (defaults is not null && clears.Length > 0 && _keypadMacroTransactionFactory is null &&
                (_softwareTriggerClearer is null || _softwareTriggerBinder is null))
                throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroSoftwareUnavailable"));

            foreach (var row in softwareShortcutRows)
            {
                if (_softwareTriggerBinder is null ||
                    _softwareTriggerResolver?.Invoke(row.ButtonId) is not { } input ||
                    !RazerSoftwareMacroAssignmentPolicy.CanAssign(input, _productId))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroSoftwareUnavailable"));
                }

                if (BuiltInAction(row) is null)
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerMappingMacroSelectionMissing"));
                }
            }

            var softwareAssignmentRows = softwareRows
                .Where(row => !row.IsHostOnly &&
                    _softwareTriggerResolver?.Invoke(row.ButtonId) is { } input &&
                    (RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input) ||
                     softwareModeRows.Contains(row) &&
                     NativeKeyboardAssignment(row.ButtonId) is not null))
                .ToArray();
            // A shortcut row may still carry the firmware action a previous build
            // wrote; its current assignment is what tells us to take the key back.
            var shortcutAssignmentRows = softwareShortcutRows
                .Where(row => !row.IsHostOnly)
                .ToArray();

            foreach (var row in assignmentRows
                         .Concat(softwareAssignmentRows)
                         .Concat(shortcutAssignmentRows))
            {
                backups.Add(new AssignmentBackup(
                    row,
                    await _transport.GetAssignmentAsync(row.ButtonId, Mode, cancellationToken)
                        .ConfigureAwait(true)));
            }

            if (UsesHostMappingTransaction)
            {
                if (_mappingProfileSaver is null ||
                    _keypadMacroTransactionFactory is null &&
                    (clears.Length > 0 || softwareModeRows.Count > 0 || softwareShortcutRows.Length > 0))
                {
                    throw new InvalidOperationException(AppStrings.Text("MacroSaveFailed"));
                }
                if (_keypadMacroTransactionFactory is not null)
                    _keypadMacroTransaction = await _keypadMacroTransactionFactory(cancellationToken).ConfigureAwait(true);
                keypadMutationStarted = true;
            }

            try
            {
                await ClearSoftwareTriggersAsync(clears, cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                await RestoreSoftwareTriggersAsync(clears).ConfigureAwait(true);
                throw;
            }

            foreach (var row in onboardRows)
            {
                await WriteMacroToSlotAsync(
                    row.SelectedMacroSlotId,
                    _localMacros[row.OptionIndex],
                    cancellationToken).ConfigureAwait(true);
            }

            foreach (var row in assignmentRows)
            {
                if (hostRemapPlans.TryGetValue(row, out var plan))
                {
                    if (plan.Outcome == HostRemapOutcome.Unsupported)
                    {
                        _log?.Invoke(
                            $"host remap unsupported: button=0x{row.ButtonId:X2} " +
                            $"target=0x{plan.TargetButtonId:X2}");
                        skipped.Add($"{row.ButtonName}: " +
                            AppStrings.Text("RazerHidMappingUnsupportedAction"));
                        continue;
                    }

                    try
                    {
                        await WriteHostRemapAsync(row, plan, backups, clears, cancellationToken)
                            .ConfigureAwait(true);
                    }
                    catch
                    {
                        await RestoreAsync(clears, backups).ConfigureAwait(true);
                        throw;
                    }

                    applied++;
                    continue;
                }

                var action = defaults is not null
                    ? new RazerHidMappingAction(string.Empty, defaults[row.ButtonId].FunctionId,
                        defaults[row.ButtonId].Data.ToArray())
                    : row.CreateAction();
                if (action is null)
                {
                    _log?.Invoke(
                        $"mapping row skipped: button=0x{row.ButtonId:X2} " +
                        $"group={row.Group} option={row.OptionIndex} " +
                        $"readable={row.IsAssignmentReadable}");
                    skipped.Add($"{row.ButtonName}: " +
                        AppStrings.Text("RazerHidMappingUnsupportedAction"));
                    continue;
                }

                try
                {
                    await _transport.SetAssignmentAsync(
                        row.ButtonId, Mode, action.FunctionId, action.Data, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch
                {
                    await RestoreAsync(clears, backups).ConfigureAwait(true);
                    throw;
                }

                applied++;
            }

            foreach (var row in softwareAssignmentRows)
            {
                var input = _softwareTriggerResolver!(row.ButtonId)!;
                try
                {
                    if (RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input))
                    {
                        var (functionId, data) = BindingAssignment(input, row.ButtonId);
                        await _transport.SetAssignmentAsync(
                            row.ButtonId, Mode, functionId, data,
                            cancellationToken).ConfigureAwait(true);
                    }
                    else if (backups.FirstOrDefault(item =>
                                 ReferenceEquals(item.Row, row))?.Assignment is { } current &&
                             NeedsNativeKeyboardAssignment(row.ButtonId, current) &&
                             NativeKeyboardAssignment(row.ButtonId) is { } native)
                    {
                        await _transport.SetAssignmentAsync(
                            row.ButtonId, Mode, native.FunctionId, native.Data,
                            cancellationToken).ConfigureAwait(true);
                    }
                }
                catch
                {
                    await RestoreAsync(clears, backups).ConfigureAwait(true);
                    throw;
                }
            }

            foreach (var row in softwareRows)
            {
                if (!softwareModeRows.Contains(row)) continue;

                try
                {
                    await WriteSoftwareModeRowAsync(row, backups, clears, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch
                {
                    await RestoreAsync(clears, backups).ConfigureAwait(true);
                    throw;
                }

                applied++;
            }

            foreach (var row in softwareShortcutRows)
            {
                await WriteShortcutRowAsync(row, backups, clears, cancellationToken)
                    .ConfigureAwait(true);
                applied++;
                row.CurrentActionText = BuiltInActionText(row);
                row.SoftwareMacroId = BuiltInAction(row)!.Id;
                row.LoadedOptionIndex = row.OptionIndex;
            }

            foreach (var row in hostOnlyOffRows)
            {
                row.CurrentActionText = DescribeAssignment(RazerHidMappingFunctions.Off, []);
                row.SoftwareMacroId = null;
                applied++;
            }

            foreach (var row in softwareRows)
            {
                var macro = ResolveSoftwareMacro(row)!;
                row.CurrentActionText = AppStrings.FormatText(
                    "RazerMappingMacroSoftwareApplied",
                    macro.Name);
                row.SoftwareMacroId = macro.Id;
                row.LoadedOptionIndex = row.OptionIndex;
            }

            foreach (var row in assignmentRows)
            {
                if (hostRemapPlans.TryGetValue(row, out var plan))
                {
                    switch (plan.Outcome)
                    {
                        case HostRemapOutcome.HostInject:
                            // The device now reports the source key; the description
                            // stays the target's native function.
                            row.SoftwareMacroId =
                                NativeMouseButtonCatalog.MacroId(plan.TargetButtonId);
                            row.LoadedOptionIndex = row.OptionIndex;
                            break;
                        case HostRemapOutcome.RestoreNativeAssignment when
                            plan.Native is { } native:
                            row.CurrentActionText =
                                DescribeAssignment(native.FunctionId, native.Data);
                            row.SoftwareMacroId = null;
                            break;
                    }

                    continue;
                }

                var action = defaults is not null
                    ? new RazerHidMappingAction(string.Empty, defaults[row.ButtonId].FunctionId,
                        defaults[row.ButtonId].Data.ToArray())
                    : row.CreateAction();
                if (action is null) continue;
                row.CurrentActionText = DescribeAssignment(action.FunctionId, action.Data);
                row.SoftwareMacroId = null;
            }

            persistMappings = _mappingProfileSaver is not null &&
                (assignmentRows.Length > 0 || shortcutAssignmentRows.Length > 0 ||
                 softwareAssignmentRows.Length > 0 ||
                 UsesHostMappingTransaction &&
                    (applied > 0 || clears.Length > 0));
            }, cancellationToken, forWrite: true).ConfigureAwait(true);

            if (applied > 0 && _mappingCompletedAsync is not null)
                await _mappingCompletedAsync(cancellationToken).ConfigureAwait(true);

            if (persistMappings)
            {
                try
                {
                    _keypadMacroTransaction?.PrepareSave();
                    await PersistMappingProfileAsync(cancellationToken, requireComplete: defaults is not null ||
                        RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(_productId)).ConfigureAwait(true);
                    keypadSaved = true;
                    _keypadMacroTransaction?.Commit();
                }
                catch
                {
                    await RestoreAsync(clears, backups).ConfigureAwait(true);
                    throw;
                }
            }

            if (applied > 0 && _afterApplyAsync is not null)
            {
                try
                {
                    await _afterApplyAsync(cancellationToken).ConfigureAwait(true);
                }
                catch when (_mappingProfileSaver is null)
                {
                    // Viper persists through this callback, so its save failure needs the same rollback.
                    await RestoreAsync(clears, backups).ConfigureAwait(true);
                    throw;
                }
            }

            var nativeDefaults = UsesLegacyMouseSoftwareMapping && defaults is not null
                ? defaults.Values.Count(assignment =>
                    assignment.FunctionId == RazerLegacyMouseMappingProtocol.PreservedNativeFunction &&
                    assignment.Data.Count == 0) : 0;
            StatusText = nativeDefaults > 0
                ? AppStrings.FormatText("LegacyMouseMappingDefaultsRestored", applied - nativeDefaults, nativeDefaults)
                : applied == 0
                ? AppStrings.Text("RazerHidMappingNothingChanged")
                : AppStrings.FormatText("RazerHidMappingSavedCount", applied);
            if (skipped.Count > 0)
            {
                ErrorText = AppStrings.FormatText(
                    "RazerHidMappingSkippedRows",
                    skipped.Count,
                    string.Join("; ", skipped));
            }
            foreach (var row in Rows.Where(row => row.Group == RazerHidMappingGroup.Macro &&
                         row.MacroTarget == MacroExecutionTarget.Software))
                row.MarkSoftwareModeLoaded();
            succeeded = true;
        }
        catch (OnboardMacroVerificationException exception)
        {
            await RestoreAsync(clears, backups).ConfigureAwait(true);
            DisableOnboardForSession();
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping apply disabled onboard writes: {exception}");
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException)
        {
            await RestoreAsync(clears, backups).ConfigureAwait(true);
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping apply failed: {exception}");
        }
        catch (OperationCanceledException)
        {
            await RestoreAsync(clears, backups).ConfigureAwait(true);
            throw;
        }
        finally
        {
            if (!succeeded)
                foreach (var previous in previousRows)
                {
                    previous.Row.SoftwareMacroId = previous.SoftwareMacroId;
                    previous.Row.LoadedOptionIndex = previous.LoadedOptionIndex;
                    previous.Row.CurrentActionText = previous.CurrentActionText;
                }
            _softwareWrites.Clear();
            _softwareSnapshots.Clear();
            if (keypadMutationStarted && !keypadSaved)
                await RestoreAssignmentsAsync(backups).ConfigureAwait(true);
            if (_keypadMacroTransaction is { } transaction)
            {
                _keypadMacroTransaction = null;
                await transaction.DisposeAsync().ConfigureAwait(true);
            }
            IsBusy = false;
            if (defaults is not null || keypadMutationStarted && !keypadSaved)
            {
                var error = ErrorText;
                var status = StatusText;
                await ReadCoreAsync(CancellationToken.None).ConfigureAwait(true);
                StatusText = defaults is not null ? status : string.Empty;
                if (!string.IsNullOrWhiteSpace(error)) ErrorText = error;
            }
            IsMappingOperationActive = false;
            IsBusy = defaults is not null;
            if (!succeeded) await RefreshMappingOwnerAfterRollbackAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(CanApply));
        }
    }

    private static string SkipReason(RazerHidMappingRowViewModel row) =>
        !row.IsAssignmentReadable
            ? AppStrings.Text("RazerHidMappingUnreadable")
            : row.Group == RazerHidMappingGroup.SoftwareProfile && !row.HasSoftwareProfileTarget
            ? row.SoftwareProfileHint
            : row.Group == RazerHidMappingGroup.Macro &&
              row.MacroTarget == MacroExecutionTarget.Software &&
              !row.CanUseSoftwareMacro
                ? AppStrings.Text("RazerMappingButtonMacroUnavailable")
                : AppStrings.Text("RazerHidMappingUnsupportedAction");

    private void DisableOnboardForSession()
    {
        _onboardWritable = false;
        foreach (var row in Rows)
        {
            row.SetOnboardAvailability(false);
        }

        OnPropertyChanged(nameof(CanApply));
    }

    internal void SetLoadError(string message)
    {
        _loaded = false;
        ClearRows();
        SelectedRow = null;
        StatusText = string.Empty;
        ErrorText = string.IsNullOrWhiteSpace(message)
            ? AppStrings.Text("RazerHidMappingReadFailed")
            : message;
        ReadErrorText = ErrorText;
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRestoreDefaults));
    }
}
