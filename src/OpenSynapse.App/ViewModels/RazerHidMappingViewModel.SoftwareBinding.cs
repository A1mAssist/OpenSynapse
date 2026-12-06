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
        if (IsBusy)
        {
            return AppStrings.Text("RazerMappingBusy");
        }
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
        if (existingBinding is { } existing &&
            (existing.ProductId != _productId ||
             existing.Layer != layer ||
             (!string.IsNullOrWhiteSpace(existing.InstanceId) &&
              !StringComparer.OrdinalIgnoreCase.Equals(existing.InstanceId, DeviceInstanceId))))
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }

        var macro = _localMacros[macroIndex];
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

        if (UsesHostMappingTransaction)
            return await BindKeypadSoftwareMacroAsync(row, macro, input, existingBinding, cancellationToken)
                .ConfigureAwait(true);

        RazerMappingAssignment? assignment = null;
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
                binding = previous is not null &&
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

            if (!hostOnly &&
                RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(input))
            {
                assignment ??= await _transport.GetAssignmentAsync(
                        row.ButtonId, Mode, cancellationToken)
                    .ConfigureAwait(true);
                var (functionId, data) = BindingAssignment(input, row.ButtonId);
                if (assignment.FunctionId != functionId ||
                    !assignment.Data.SequenceEqual(data))
                {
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
                    await _transport.SetAssignmentAsync(
                            row.ButtonId, Mode, native.FunctionId, native.Data, cancellationToken)
                        .ConfigureAwait(true);
                }
            }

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
            if (error is not null)
            {
                await RestoreAsync(clears, assignment is null ? [] : [new(row, assignment)]).ConfigureAwait(true);
                IsBusy = false;
                await ReloadAfterBindFailureAsync().ConfigureAwait(true);
                return error;
            }
            if (_mappingCompletedAsync is not null)
                await _mappingCompletedAsync(cancellationToken).ConfigureAwait(true);
            if (!hostOnly && _mappingProfileSaver is not null)
                await PersistMappingProfileAsync(cancellationToken,
                    requireComplete: input.Kind == MacroInputKind.NagaSideButton).ConfigureAwait(true);
            succeeded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RestoreAsync(clears, assignment is null ? [] : [new(row, assignment)]).ConfigureAwait(true);
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            await RestoreAsync(clears, assignment is null ? [] : [new(row, assignment)]).ConfigureAwait(true);
            IsBusy = false;
            await ReloadAfterBindFailureAsync().ConfigureAwait(true);
            _log?.Invoke($"software macro bind failed: {exception}");
            return MappingErrorText(exception);
        }
        finally
        {
            _softwareWrites.Clear();
            _softwareSnapshots.Clear();
            IsMappingOperationActive = false;
            IsBusy = false;
            if (!succeeded) await RefreshMappingOwnerAfterRollbackAsync().ConfigureAwait(true);
        }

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
                    if (!committed) await RestoreAssignmentsAsync([backup]).ConfigureAwait(true);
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
            IsBusy = false;
            IsMappingOperationActive = false;
            if (!committed) await ReloadAfterBindFailureAsync().ConfigureAwait(true);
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
        if (_softwareTriggerResolver?.Invoke(row.ButtonId) is not { } input)
        {
            return false;
        }

        var (functionId, data) = BindingAssignment(input, row.ButtonId);
        return assignment.FunctionId == functionId && assignment.Data.SequenceEqual(data);
    }

    private async Task RestoreBindingAssignmentAsync(
        byte buttonId,
        RazerMappingAssignment? assignment,
        CancellationToken cancellationToken)
    {
        if (assignment is null)
        {
            return;
        }

        try
        {
            await _transport.SetAssignmentAsync(
                    buttonId,
                    Mode,
                    assignment.FunctionId,
                    assignment.Data,
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception) ||
                                           exception is OperationCanceledException)
        {
            _log?.Invoke($"mapping button {buttonId} restore failed: {exception.Message}");
        }
    }

    private async Task ReloadAfterBindFailureAsync()
    {
        try
        {
            await ReadAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _log?.Invoke($"mapping reload after bind failure failed: {exception.Message}");
        }
    }
}
