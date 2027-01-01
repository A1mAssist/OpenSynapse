using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    /// <summary>
    /// Binds a key captured on the macro page. Private Razer keys need the
    /// device assignment turned off first, otherwise the macro and the native
    /// action both fire. The original assignment is stored in the binding so
    /// clearing the macro can restore it.
    /// </summary>
    internal async Task<string?> BindSoftwareMacroAsync(
        string macroId,
        MacroInput input,
        MacroTriggerMode triggerMode,
        MacroPlaybackMode playbackMode,
        int repeatCount,
        bool hyperShiftLayer,
        MacroSoftwareBinding? existingBinding,
        CancellationToken cancellationToken)
    {
        if (_softwareTriggerBinder is null || _softwareTriggerResolver is null ||
            !RazerSoftwareMacroAssignmentPolicy.CanAssign(input, _productId))
        {
            return input.Kind == MacroInputKind.NagaSideButton
                ? SoftwareMappingAvailabilityText : AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }
        if (IsBusy || _readStarting != 0 || IsMappingOperationActive)
        {
            return AppStrings.Text("RazerMappingBusy");
        }
        var profileEdit = CaptureProfileEdit?.Invoke();
        ErrorText = string.Empty;
        if (hyperShiftLayer && !_canObserveHyperShiftLayer)
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }
        if (string.IsNullOrWhiteSpace(input.InstanceId))
        {
            input.InstanceId = DeviceInstanceId;
        }
        else if (!string.IsNullOrWhiteSpace(DeviceInstanceId) &&
                 !StringComparer.OrdinalIgnoreCase.Equals(input.InstanceId, DeviceInstanceId))
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }

        var layer = (byte)(hyperShiftLayer ? 1 : 0);
        var layerChanged = LayerIndex != layer;
        if (layerChanged)
        {
            _layerIndex = layer;
            OnPropertyChanged(nameof(LayerIndex));
            OnPropertyChanged(nameof(HyperShiftSoftwareUnavailableVisibility));
        }
        var readRows = !_loaded || layerChanged;
        if (readRows)
        {
            await ReadAsync(cancellationToken).ConfigureAwait(true);
            if (!_loaded)
            {
                return ErrorText.Length > 0
                    ? ErrorText
                    : AppStrings.Text("RazerHidMappingReadFailed");
            }
        }
        else
        {
            await RefreshMacroContextAsync(cancellationToken).ConfigureAwait(true);
        }
        if (profileEdit?.IsCurrent() == false) return AppStrings.Text("SettingAutoApplyCancelled");
        var inputRow = Rows.FirstOrDefault(candidate =>
            ResolveSoftwareTrigger(candidate.ButtonId) is { } candidateInput &&
            candidateInput.Matches(input));
        var boundRow = existingBinding is { } bound
            ? Rows.FirstOrDefault(candidate => candidate.ButtonId == bound.ButtonId)
            : null;
        // The captured key decides the row. An older binding is only reused
        // when that same row also reports this key (for example an alias row).
        var boundMatchesInput = boundRow is not null &&
            ResolveSoftwareTrigger(boundRow.ButtonId) is { } boundInput &&
            boundInput.Matches(input);
        var row = boundMatchesInput ? boundRow : inputRow ??
            (UsesHostMappingTransaction ? null : boundRow);
        if (row is null)
        {
            return AppStrings.Text("RazerMappingMacroTriggerMissing");
        }
        if (!row.CanUseSoftwareMacro)
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }

        var macroIndex = LocalMacroIndex(macroId);
        if (macroIndex < 0)
        {
            return AppStrings.Text("MacroTriggerMacroMissing");
        }
        if (existingBinding is { } existing && (existing.Layer != layer || !BindingBelongsToDevice(existing)))
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }

        var macro = _localMacros[macroIndex];
        if (!macro.Enabled) return AppStrings.FormatText("RazerMappingMacroDisabled", macro.Name);
        row.GroupIndex = (int)RazerHidMappingGroup.Macro;
        row.MacroTargetIndex = (int)MacroExecutionTarget.Software;
        row.OptionIndex = macroIndex;
        row.SoftwareTriggerModeIndex = SoftwareTriggerModeIndex(triggerMode);
        row.ExecutionModeIndex = (int)playbackMode;
        row.ExecutionRepeatCount = Math.Clamp(repeatCount, 1, MacroDefinition.MaxRepeatCount);

        if (ValidateSoftwareMacro(macro, row.ExecutionMode) is { } validationError)
            return validationError;
        try { await EnsureSoftwareMappingReadyAsync(input, cancellationToken).ConfigureAwait(true); }
        catch (Exception exception) when (IsExpected(exception)) { return MappingErrorText(exception); }
        if (profileEdit?.IsCurrent() == false) return AppStrings.Text("SettingAutoApplyCancelled");

        if (UsesHostMappingTransaction)
            return await BindKeypadSoftwareMacroAsync(row, macro, input, existingBinding, cancellationToken)
                .ConfigureAwait(true);

        RazerMappingAssignment? assignment = null;
        AssignmentBackup? attempted = null;
        var binding = existingBinding is not null &&
                      existingBinding.ButtonId == row.ButtonId
            ? existingBinding
            : null;
        var hostOnly = row.IsHostOnly;
        var clears = input.Kind == MacroInputKind.NagaSideButton ? SoftwareTriggersToClear([row]) : [];
        if (clears.Length > 0 && _softwareTriggerClearer is null)
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        var succeeded = false;
        _softwareWrites.Clear();
        _softwareSnapshots.Clear();
        IsMappingOperationActive = true;
        _profileEdit = profileEdit;
        IsBusy = true;
        try
        {
            if (binding is null && !hostOnly)
            {
                assignment = await _transport.GetAssignmentAsync(
                        row.ButtonId, Mode, cancellationToken)
                    .ConfigureAwait(true);
                var previous = row.SoftwareMacroId is { } oldMacroId
                    ? FindMacroById(oldMacroId) is { } oldMacro
                        ? SoftwareBindingFor(oldMacro, input, hyperShiftLayer)
                        : null
                    : null;
                binding = previous is not null && BindingBelongsToDevice(previous) &&
                    previous.Layer == Mode &&
                    previous.ButtonId == row.ButtonId &&
                    IsAssignmentWrittenByBinding(row, assignment)
                    ? new MacroSoftwareBinding
                    {
                        ProductId = _productId,
                        InstanceId = previous.InstanceId ?? DeviceInstanceId,
                        Layer = Mode,
                        ButtonId = row.ButtonId,
                        OriginalFunctionId = previous.OriginalFunctionId,
                        OriginalData = previous.OriginalData.ToList(),
                    }
                    : new MacroSoftwareBinding
                {
                    ProductId = _productId,
                    InstanceId = DeviceInstanceId,
                    Layer = Mode,
                    ButtonId = row.ButtonId,
                    OriginalFunctionId = assignment.FunctionId,
                    OriginalData = assignment.Data.ToList(),
                };
            }

            if (!hostOnly && NeedsBindingAssignment(input, row.ButtonId))
            {
                assignment ??= await _transport.GetAssignmentAsync(
                        row.ButtonId, Mode, cancellationToken)
                    .ConfigureAwait(true);
                var (functionId, data) = BindingAssignment(input, row.ButtonId);
                if (assignment.FunctionId != functionId ||
                    !assignment.Data.SequenceEqual(data))
                {
                    attempted = new(row, assignment);
                    await _transport.SetAssignmentAsync(
                            row.ButtonId, Mode, functionId, data, cancellationToken)
                        .ConfigureAwait(true);
                }
            }
            else if (!hostOnly &&
                     NativeKeyboardAssignment(row.ButtonId) is { } native)
            {
                assignment ??= await _transport.GetAssignmentAsync(
                        row.ButtonId, Mode, cancellationToken)
                    .ConfigureAwait(true);
                if (NeedsNativeKeyboardAssignment(row.ButtonId, assignment) &&
                    (assignment.FunctionId != native.FunctionId ||
                     !assignment.Data.SequenceEqual(native.Data)))
                {
                    attempted = new(row, assignment);
                    await _transport.SetAssignmentAsync(
                            row.ButtonId, Mode, native.FunctionId, native.Data, cancellationToken)
                        .ConfigureAwait(true);
                }
            }

            if (!IsProfileEditCurrent) throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
            await ClearSoftwareTriggersAsync(clears, cancellationToken).ConfigureAwait(true);
            var error = await BindSoftwareTriggerAsync(
                    macroId,
                    input,
                    triggerMode,
                    playbackMode,
                    Math.Clamp(repeatCount, 1, MacroDefinition.MaxRepeatCount),
                    hyperShiftLayer,
                    binding,
                    cancellationToken)
                .ConfigureAwait(true);
            if (error is not null) return error;
            if (_mappingCompletedAsync is not null)
                await _mappingCompletedAsync(cancellationToken).ConfigureAwait(true);
            if (!hostOnly && _mappingProfileSaver is not null)
                await PersistMappingProfileAsync(cancellationToken,
                    requireComplete: input.Kind == MacroInputKind.NagaSideButton).ConfigureAwait(true);
            succeeded = true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException)
        {
            _log?.Invoke($"software macro bind failed: {exception}");
            return MappingErrorText(exception);
        }
        finally
        {
            try
            {
                if (!succeeded && IsProfileEditCurrent)
                {
                    await RestoreAsync(attempted is null ? [] : [attempted]).ConfigureAwait(true);
                    await ReloadDuringMappingOperationAsync().ConfigureAwait(true);
                }
            }
            finally
            {
                _softwareWrites.Clear();
                _softwareSnapshots.Clear();
                IsBusy = false;
                if (!succeeded && IsProfileEditCurrent) await RefreshMappingOwnerAfterRollbackAsync().ConfigureAwait(true);
                IsMappingOperationActive = false;
            }
        }

        if (profileEdit?.IsCurrent() == false) return AppStrings.Text("SettingAutoApplyCancelled");
        row.CurrentActionText = AppStrings.FormatText(
            "RazerMappingMacroSoftwareApplied", macro.Name);
        row.SoftwareMacroId = macroId;
        row.SetMacroSlotWarning(string.Empty);
        row.MarkSoftwareModeLoaded();
        row.LoadedOptionIndex = macroIndex;
        StatusText = AppStrings.FormatText("RazerMappingMacroSoftwareApplied", macro.Name);
        return null;
    }

    private async Task<string?> BindKeypadSoftwareMacroAsync(
        RazerHidMappingRowViewModel row, MacroDefinition macro, MacroInput input,
        MacroSoftwareBinding? existingBinding, CancellationToken cancellationToken)
    {
        if (_keypadMacroTransactionFactory is null || _mappingProfileSaver is null)
            return AppStrings.Text("MacroSaveFailed");

        string? error = null;
        var committed = false;
        IsMappingOperationActive = true;
        IsBusy = true;
        try
        {
            await _transport.RunInMappingModeAsync(async token =>
            {
                var backup = new AssignmentBackup(row,
                    await _transport.GetAssignmentAsync(row.ButtonId, Mode, token).ConfigureAwait(true));
                var clears = SoftwareTriggersToClear([row]);
                _keypadMacroTransaction = await _keypadMacroTransactionFactory(token).ConfigureAwait(true);
                var attempted = false;
                try
                {
                    var binding = existingBinding is not null && existingBinding.ButtonId == row.ButtonId &&
                        IsAssignmentWrittenByBinding(row, backup.Assignment)
                        ? existingBinding.Clone()
                        : SoftwareBindingFor(macro, input, LayerIndex == 1) is { } currentBinding &&
                            IsAssignmentWrittenByBinding(row, backup.Assignment)
                            ? currentBinding
                            : CreateSoftwareBinding(row, [backup], clears);
                    await ClearSoftwareTriggersAsync(clears, token).ConfigureAwait(true);
                    attempted = true;
                    await _transport.SetAssignmentAsync(row.ButtonId, Mode,
                        RazerHidMappingFunctions.Off, [], token).ConfigureAwait(true);
                    error = await BindSoftwareTriggerAsync(macro.Id, input, row.TriggerMode,
                        row.ExecutionMode, row.EffectiveExecutionRepeatCount, LayerIndex == 1,
                        binding, token).ConfigureAwait(true);
                    if (error is not null) return;
                    _keypadMacroTransaction.PrepareSave();
                    await PersistMappingProfileAsync(token).ConfigureAwait(true);
                    committed = true;
                    _keypadMacroTransaction.Commit();
                }
                finally
                {
                    if (!committed && attempted) await RestoreAssignmentsAsync([backup]).ConfigureAwait(true);
                    var transaction = _keypadMacroTransaction!;
                    _keypadMacroTransaction = null;
                    await transaction.DisposeAsync().ConfigureAwait(true);
                }
            }, cancellationToken, forWrite: true).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            error = MappingErrorText(exception);
            _log?.Invoke($"keypad macro bind failed: {exception}");
        }
        finally
        {
            try
            {
                if (!committed) await ReloadDuringMappingOperationAsync().ConfigureAwait(true);
            }
            finally
            {
                IsMappingOperationActive = false;
                IsBusy = false;
            }
        }

        if (error is not null)
        {
            ErrorText = error;
            return error;
        }
        row.CurrentActionText = AppStrings.FormatText("RazerMappingMacroSoftwareApplied", macro.Name);
        row.SoftwareMacroId = macro.Id;
        row.SetMacroSlotWarning(string.Empty);
        row.MarkSoftwareModeLoaded();
        row.LoadedOptionIndex = LocalMacroIndex(macro.Id);
        StatusText = row.CurrentActionText;
        return null;
    }

    private bool BindingBelongsToDevice(MacroSoftwareBinding binding) =>
        RazerProductAliases.Canonical(binding.ProductId) == RazerProductAliases.Canonical(_productId) &&
        (string.IsNullOrWhiteSpace(binding.InstanceId) ||
         StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, DeviceInstanceId));

    // A global mouse hook can match a button on a second mouse. It does not
    // authorize rewriting that mouse when the user saves another row.
    private bool OwnsAssignment(RazerHidMappingRowViewModel row, MacroInput input) =>
        ResolveSoftwareMacro(row) is { } macro &&
        SoftwareBindingFor(macro, input, Mode == 1) is { } binding &&
        binding.Layer == Mode && binding.ButtonId == row.ButtonId && BindingBelongsToDevice(binding);

    // A writable mouse button may still emit a keyboard shortcut, or be Off.
    // The host hook needs the actual button report. Do not write a virtual
    // alias or require device writes for a software-only transport.
    private bool NeedsBindingAssignment(MacroInput input, byte buttonId) =>
        RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input) ||
        _canWrite && _deviceKind == RazerMappingDeviceKind.Mouse &&
        input.Kind == MacroInputKind.MouseButton && buttonId is >= 1 and <= 5 && input.MouseButton == buttonId;

    private (byte FunctionId, byte[] Data) BindingAssignment(MacroInput input, byte buttonId) =>
        input.Kind == MacroInputKind.NagaSideButton
            ? RazerMappingDefaults.Get(_productId, false, buttonId, 0) is { FunctionId: RazerHidMappingFunctions.KeyCode } native
                ? (native.FunctionId, native.Data.ToArray())
                : throw new NotSupportedException(AppStrings.Text("RazerMappingSoftwareConnectionUnavailable"))
            : RazerSoftwareMacroAssignmentPolicy.NeedsOff(input)
            ? (RazerHidMappingFunctions.Off, [])
            : NativeKeyboardAssignment(buttonId) ?? (RazerHidMappingFunctions.ButtonCode,
                [RazerSoftwareMacroAssignmentPolicy.SelfMappingButtonCode(input, buttonId)]);

    private async Task RefreshMappingOwnerAfterRollbackAsync()
    {
        if (_mappingCompletedAsync is null) return;
        try { await _mappingCompletedAsync(CancellationToken.None).ConfigureAwait(true); }
        catch (Exception exception) when (IsExpected(exception))
        {
            _log?.Invoke($"mapping owner restore failed: {exception.Message}");
        }
    }

    private bool IsAssignmentWrittenByBinding(
        RazerHidMappingRowViewModel row,
        RazerMappingAssignment assignment)
    {
        if (ResolveSoftwareTrigger(row.ButtonId) is not { } input)
        {
            return false;
        }

        var (functionId, data) = BindingAssignment(input, row.ButtonId);
        return assignment.FunctionId == functionId && assignment.Data.SequenceEqual(data);
    }

    private async Task ReloadDuringMappingOperationAsync()
    {
        try
        {
            await _transport.RunInMappingModeAsync(token => ReadCoreAsync(token, duringMappingOperation: true),
                CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            SetLoadError(MappingErrorText(exception));
            _log?.Invoke($"mapping reload failed: {exception.Message}");
        }
    }
}
