using System.ComponentModel;
using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel : INotifyPropertyChanged
{
    private void ClearRows()
    {
        Rows.Clear();
        LeftRows.Clear();
        RightRows.Clear();
        TableRows.Clear();
        SelectedRow = null;
        OnPropertyChanged(nameof(TableVisibility));
        OnPropertyChanged(nameof(CanApply));
    }

    private void PopulateStageRows()
    {
        LeftRows.Clear();
        RightRows.Clear();
        if (_layout is not null)
        {
            var ordered = Rows
                .Where(row => _layout.Hotspots.ContainsKey(row.ButtonId))
                .Select(row => (Row: row, Hotspot: _layout.Hotspots[row.ButtonId]))
                .OrderBy(item => item.Hotspot.Y)
                .ToArray();
            foreach (var (row, hotspot) in ordered)
            {
                if (hotspot.IsLeft)
                {
                    LeftRows.Add(row);
                }
                else
                {
                    RightRows.Add(row);
                }
            }

            // Keys the product bundle does not place on the photo (the 009C DPI
            // buttons) still get a callout so they can be edited, just without
            // a connector line.
            foreach (var row in Rows.Where(row =>
                !RazerNagaSideButtonResolver.IsNagaProduct(_productId, null) &&
                !_layout.Hotspots.ContainsKey(row.ButtonId)))
            {
                LeftRows.Add(row);
            }
        }

        PopulateFallbackRows();
        OnPropertyChanged(nameof(TableVisibility));
    }

    // Keep only the rows the art cannot address: the keyboard SVG selects one key
    // per click, and mouse callouts already cover every hotspot row.
    private void PopulateFallbackRows()
    {
        TableRows.Clear();
        if (_layout is not null)
        {
            // Different Naga plates share one picture; keep their unplaced keys reachable
            // without stretching the photo's callouts across dozens of rows.
            if (RazerNagaSideButtonResolver.IsNagaProduct(_productId, null))
                foreach (var row in Rows.Where(row => !_layout.Hotspots.ContainsKey(row.ButtonId)))
                    TableRows.Add(row);
            return;
        }

        var mapped = _keyboardLayout?.ButtonIdsByKeyName.Values.ToHashSet();
        foreach (var row in Rows.Where(row => mapped is null || !mapped.Contains(row.ButtonId)))
        {
            TableRows.Add(row);
        }
    }

    private void ReplaceRows(
        IReadOnlyList<RazerHidMappingRowViewModel> rows,
        byte? selectedButtonId)
    {
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        // Private-key names do not depend on the product art being cached.
        if (_deviceKind == RazerMappingDeviceKind.Mouse)
        {
            RazerHidMappingRowViewModel.ApplyButtonNames(rows, null, _productId);
        }

        PopulateStageRows();
        SelectedRow = selectedButtonId is { } id
            ? rows.FirstOrDefault(row => row.ButtonId == id)
            : null;
        OnPropertyChanged(nameof(CanApply));
    }

    private bool _readQueued;
    private int _readStarting;
    private bool _readUnavailable;
    private byte _readingMode;
    private bool _hasReadAnyLayer;
    private byte? _requestedButton;
    private byte[]? _layoutButtonIds;

    internal async Task FocusButtonAsync(byte layer, byte button, CancellationToken token)
    {
        _requestedButton = button;
        var sameLayer = LayerIndex == layer;
        LayerIndex = layer;
        if (sameLayer && IsLoaded && !IsBusy)
        {
            SelectedRow = Rows.FirstOrDefault(row => row.ButtonId == button);
            _requestedButton = null;
        }
        else await EnsureLoadedAsync(token);
    }

    public Task EnsureLoadedAsync(
        CancellationToken cancellationToken = default,
        bool allowRetry = false)
    {
        if (IsLoaded || IsBusy || (_readUnavailable && !allowRetry))
        {
            return Task.CompletedTask;
        }

        return ReadAsync(cancellationToken, force: _readUnavailable);
    }

    /// <summary>
    /// Reads the current layer. A layer change while a read is running queues one
    /// more read so the rows always end up on the layer the user selected.
    /// </summary>
    public async Task ReadAsync(CancellationToken cancellationToken = default, bool force = false)
    {
        if (force)
        {
            _readUnavailable = false;
            _transport.ClearMappingUnavailable();
        }

        // A second view can load before the asynchronous session sets IsBusy.
        if (IsBusy || Interlocked.CompareExchange(ref _readStarting, 1, 0) != 0)
        {
            // The view raises DataContextChanged and Loaded for the same layer; queue a
            // second read only when the requested layer actually changed.
            if (Mode != _readingMode) _readQueued = true;
            return;
        }

        _readingMode = Mode;
        try
        {
            // Load the product layout before entering mapping mode: the manifest is
            // shared with the page art, and downloading it inside the HID session
            // would keep the device in driver mode for the whole transfer.
            if (_deviceKind == RazerMappingDeviceKind.Keyboard && _layoutButtonIds is null)
            {
                _layoutButtonIds = await _assetService
                    .GetFallbackButtonIdsAsync(_productId, _deviceKind, cancellationToken, _transport.KnownEditionId ?? 0)
                    .ConfigureAwait(true);
            }
            if (_layoutButtonIds is { Length: > 0 } fallbackIds)
            {
                _transport.UseFallbackButtonIds(fallbackIds);
            }

            await _transport.RunInMappingModeAsync(async token =>
            {
                do
                {
                    _readQueued = false;
                    _readingMode = Mode;
                    await ReadCoreAsync(token).ConfigureAwait(true);
                } while (_readQueued && !token.IsCancellationRequested);
            }, cancellationToken).ConfigureAwait(true);
            await RefreshSoftwareMappingAvailabilityAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Mode setup/restoration happens outside ReadCoreAsync; keep its error visible.
            _loaded = false;
            MarkReadUnavailable(exception);
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            ReadErrorText = ErrorText;
            _log?.Invoke($"mapping read session failed: {exception}");
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(CanApply));
        }
        finally
        {
            Volatile.Write(ref _readStarting, 0);
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanRestoreDefaults));
        }
    }

    private async Task<byte[]> ReadButtonIdsAsync(byte mode, CancellationToken cancellationToken)
    {
        var ids = (await _transport.GetButtonIdsAsync(cancellationToken).ConfigureAwait(true)).ToArray();
        if (UsesHostKeyboard) return ids;
        if (ids.Length > 0 && ids.Distinct().Count() != ids.Length)
        {
            _log?.Invoke(
                $"mapping pid=0x{_productId:X4} returned duplicate key ids: " +
                string.Join(",", ids.Select(id => id.ToString("X2", CultureInfo.InvariantCulture))));
            ids = [];
        }
        if (ids.Length == 0)
        {
            // Razer's UI keeps these ids in the product bundle when the firmware returns no button list.
            ids = IsLegacyMappingMouse
                ? RazerLegacyMouseMappingProtocol.ForProduct(_productId).ButtonIds.ToArray()
                : _layoutButtonIds ?? await _assetService.GetFallbackButtonIdsAsync(
                    _productId, _deviceKind, cancellationToken, _transport.KnownEditionId ?? 0)
                    .ConfigureAwait(true);
        }

        // 0x8F answers in one 80-byte report, so a full-size key table cannot fit:
        // 0295 lists 104 keys but at most 78 ids fit. Merge the product layout so
        // the tail of the table stays editable instead of silently disappearing.
        if (_deviceKind == RazerMappingDeviceKind.Keyboard && ids.Length > 0 &&
            _layoutButtonIds is { Length: > 0 } layoutIds)
        {
            var merged = ids.Concat(layoutIds).Distinct().Order().ToArray();
            if (merged.Length > ids.Length)
            {
                _log?.Invoke(
                    $"mapping pid=0x{_productId:X4} firmware list carried {ids.Length} keys; " +
                    $"layout restored {merged.Length - ids.Length}");
            }

            ids = merged;
        }

        // Media keys must survive incomplete firmware lists and analog-layout fallbacks.
        if (_deviceKind == RazerMappingDeviceKind.Keyboard)
        {
            ids = ids.Concat(RazerKeypadKeyCatalog.ExtraButtonIds(_productId))
                .Concat(RazerKeyboardExtraKeyCatalog.ExtraButtonIds(_productId))
                .Distinct().Order().ToArray();
        }

        var additional = await _transport.GetAdditionalButtonIdsAsync(mode, cancellationToken)
            .ConfigureAwait(true);
        if (additional.Count > 0)
        {
            ids = ids.Concat(additional).Distinct().Order().ToArray();
        }

        _log?.Invoke(ids.Length == 0
            ? $"mapping pid=0x{_productId:X4}: the device returned no button list"
            : $"mapping pid=0x{_productId:X4} buttons: {string.Join(",", ids.Select(id => id.ToString("X2", CultureInfo.InvariantCulture)))}");
        return ids.Where(id => id != 0).ToArray();
    }

    private async Task ReadCoreAsync(CancellationToken cancellationToken, bool duringMappingOperation = false)
    {
        if (IsBusy && !duringMappingOperation) return;
        var mode = Mode;
        var selectedButtonId = _requestedButton ?? _selectedRow?.ButtonId;
        try
        {
            IsBusy = true;
            ErrorText = string.Empty;
            await RefreshMacroContextAsync(cancellationToken).ConfigureAwait(true);
            if (SupportsKeymaps)
            {
                try
                {
                    await RefreshKeymapsAsync(cancellationToken).ConfigureAwait(true);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _log?.Invoke($"mapping keymap read failed: {exception.Message}");
                }
            }
            _joroSlot = IsJoroFn && _transport.SupportsMappingProfileSlots
                ? await _transport.GetActiveMappingProfileIdAsync(cancellationToken).ConfigureAwait(true) : null;
            var ids = await ReadButtonIdsAsync(mode, cancellationToken).ConfigureAwait(true);
            IReadOnlyDictionary<byte, RazerMappingAssignment>? preloaded = null;
            if (ids.Length > 1)
            {
                try
                {
                    // Multi-key firmware reads eight keys per request; the per-key path
                    // below is the fallback for any key the batch leaves out.
                    preloaded = await _transport.GetAssignmentsAsync(
                            ids.Where(id => !IsFixedSideKey(_productId, id)).ToArray(), mode, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _log?.Invoke($"mapping batch read failed: {exception.Message}");
                }
            }
            IReadOnlyDictionary<byte, RazerAnalogActuation> actuations = new Dictionary<byte, RazerAnalogActuation>();
            try { actuations = await _transport.GetActuationsAsync(ids, cancellationToken).ConfigureAwait(true); }
            catch (Exception exception) when (IsExpected(exception))
            {
                _log?.Invoke($"mapping actuation read failed: {exception.Message}");
            }
            var rows = new List<RazerHidMappingRowViewModel>(ids.Length);
            var activeKeymapDefinition = SupportsKeymaps ? ActiveKeymapDefinition() : null;
            var activeKeymapId = activeKeymapDefinition?.Id ?? RazerKeypadMappingRuntime.DefaultKeymapId;
            // Probing opens and closes the ViGEm bus handle once. It creates no
            // controller and installs nothing, so a missing driver shows up as an
            // explicit "unavailable" row instead of bindings that silently do nothing.
            var gamepadOutputStatus = SupportsKeymaps &&
                _productId == RazerKeypadInputCatalog.ProductId
                ? RazerViGEmVirtualGamepadOutput.Probe()
                : null;
            var gamepadBindings = activeKeymapDefinition?.GamepadBindings?
                .Where(binding => binding.KeymapId == activeKeymapId)
                .GroupBy(binding => (binding.ButtonId, binding.Mode))
                .ToDictionary(group => group.Key, group => group.First().Copy())
                ?? [];
            var defaults = _freeSlots.ToList();
            var unreadable = 0;
            var unsupported = 0;
            var lightingConflict = false;
            var softwareProfiles = _softwareProfileProvider?.Invoke();
            var onboardProfiles = _onboardProfileProvider?.Invoke() ?? [];
            foreach (var id in ids.Where(id => id != 0))
            {
                var reserved = IsReservedKeyboardKey(id, mode);
                var softwareTrigger = reserved ? null : ResolveSoftwareTrigger(id);
                if (!reserved && softwareTrigger is null &&
                    !RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(_productId, id, out _))
                {
                    _log?.Invoke($"mapping pid=0x{_productId:X4} button 0x{id:X2} has no software trigger");
                }
                var row = new RazerHidMappingRowViewModel(
                    id,
                    _localMacroOptions,
                    _macrosAvailable && _onboardWritable,
                    softwareTrigger is not null &&
                    RazerSoftwareMacroAssignmentPolicy.CanAssign(softwareTrigger, _productId) &&
                    _softwareTriggerBinder is not null &&
                    (_canWrite ||
                     !RazerSoftwareMacroAssignmentPolicy.NeedsDeviceAssignment(softwareTrigger)) &&
                    (LayerIndex == 0 || _canObserveHyperShiftLayer),
                    _catalog,
                    hostOnly: false,
                    softwareProfiles: softwareProfiles,
                    onboardProfiles: onboardProfiles);
                row.PropertyChanged += OnRowPropertyChanged;
                byte? assignedSlot = null;
                bool? assignmentIsOff = null;
                RazerHidDecodedMapping? decoded = null;
                RazerMappingAssignment? assignment = null;
                Exception? readError = null;
                RazerKeypadGamepadBinding? rowGamepadBinding = null;
                var fixedTklSideKey = IsFixedSideKey(_productId, id);
                if (!fixedTklSideKey && preloaded?.TryGetValue(id, out var batched) == true)
                {
                    assignment = batched;
                }
                else
                {
                    for (var attempt = 0; attempt < (fixedTklSideKey ? 0 : 3); attempt++)
                    {
                        try
                        {
                            assignment = await _transport.GetAssignmentAsync(id, mode, cancellationToken)
                                .ConfigureAwait(true);
                            readError = null;
                            break;
                        }
                        catch (Exception exception) when (IsExpected(exception))
                        {
                            readError = exception;
                            if (!IsRetryableMappingRead(exception) || attempt == 2)
                            {
                                break;
                            }

                            await Task.Delay(
                                    TimeSpan.FromMilliseconds(40 * (attempt + 1)),
                                    cancellationToken)
                                .ConfigureAwait(true);
                        }
                    }
                }

                if (reserved)
                {
                    row.SetAssignmentReadable(false);
                    row.CurrentActionText = AppStrings.Text("KeyboardSoftwareReserved");
                }
                else if (assignment is { } readAssignment)
                {
                    row.ConfigureActuation(_productId, readAssignment.Actuation ??
                        (actuations.TryGetValue(id, out var band) ? band : (RazerAnalogActuation?)null), _canWrite);
                    assignedSlot = MacroSlotOf(readAssignment.FunctionId, readAssignment.Data);
                    assignmentIsOff = readAssignment.FunctionId == RazerHidMappingFunctions.Off;
                    decoded = _catalog is RazerViperMappingActionCatalog
                        ? null
                        : _catalog.Decode(readAssignment.FunctionId, readAssignment.Data);
                    if (UsesHostWindowsChords &&
                        decoded?.Group == RazerHidMappingGroup.WindowsShortcut &&
                        readAssignment.FunctionId == RazerHidMappingFunctions.KeyCode &&
                        RazerHidMappingActions.DecodeKeyboardKey(
                            readAssignment.FunctionId, readAssignment.Data) is { } keyboardDecoded)
                    {
                        // A raw Ctrl/Alt chord shares its bytes with a shortcut
                        // preset. Without a software trigger it is still the
                        // keyboard-key binding the user saved, not a preset.
                        decoded = keyboardDecoded;
                    }
                    row.CurrentActionText = DescribeAssignment(
                        readAssignment.FunctionId,
                        readAssignment.Data);
                    if (RazerKeypadInputCatalog.IsHostGamepadFunction(readAssignment.FunctionId))
                    {
                        rowGamepadBinding = gamepadBindings.TryGetValue((id, mode), out var savedBinding)
                            ? savedBinding
                            : RazerKeypadGamepadActions.FromAssignment(
                                new RazerHidButtonAssignment(
                                    id, mode, readAssignment.FunctionId, readAssignment.Data.ToArray()),
                                activeKeymapId);
                    }
                }
                else if (fixedTklSideKey)
                {
                    row.SetAssignmentReadable(false);
                    row.CurrentActionText =
                        $"{DescribeAssignment(RazerHidMappingFunctions.Win8ShortcutsKey, [100])} · " +
                        AppStrings.Text("Loc_AAABCC9222.Text");
                }
                else
                {
                    unreadable++;
                    lightingConflict |= readError is RazerEndpointContentionException;
                    if (readError is NotSupportedException)
                    {
                        unsupported++;
                    }
                    row.SetAssignmentReadable(false);
                    row.CurrentActionText = AppStrings.Text("RazerHidMappingUnreadable");
                    _log?.Invoke(
                        $"mapping button {id} read failed ({readError?.GetType().Name}): {readError?.Message}");
                }

                var preferred = defaults.Count > 0 ? defaults[0] : (byte?)null;
                if (preferred is { } value) defaults.Remove(value);
                var slotOptions = FreeSlotChoices();
                if (assignedSlot is { } assigned && slotOptions.All(option => option.Id != assigned))
                {
                    slotOptions = slotOptions
                        .Prepend(new RazerMacroSlotOption(assigned, SlotName(assigned)))
                        .ToArray();
                }
                row.SetMacroSlots(slotOptions, assignedSlot, preferred);
                var localMacroIndex = -1;
                if (assignedSlot is { } assignedMacroSlot &&
                    _slotLocalMacroIds.TryGetValue(assignedMacroSlot, out var macroId))
                {
                    localMacroIndex = LocalMacroIndex(macroId);
                }
                if (decoded is not null)
                {
                    row.ApplyDecodedMapping(decoded, localMacroIndex);
                }
                else if (localMacroIndex >= 0)
                {
                    row.OptionIndex = localMacroIndex;
                }
                row.ConfigureGamepad(
                    _productId, mode, activeKeymapId, rowGamepadBinding, _canWrite, gamepadOutputStatus);

                var profileSwitch = softwareTrigger is not null &&
                    (LayerIndex == 0 || _canObserveHyperShiftLayer)
                    ? FindProfileSwitchMacro(softwareTrigger, LayerIndex == 1, id) : null;
                if (profileSwitch is not null &&
                    ProfileSwitchActionCatalog.TryParse(profileSwitch.Id, out var switchRequest))
                {
                    if (row.CanUseSoftwareMacro)
                    {
                        if (switchRequest.Kind == ProfileSwitchKind.Specific &&
                            switchRequest.TargetName is { } target)
                            row.UseSoftwareProfile(target);
                        else if (switchRequest.Kind != ProfileSwitchKind.Specific)
                            row.UseSoftwareNavigation(switchRequest.Kind);
                        else
                            row.GroupIndex = (int)RazerHidMappingGroup.Keep;
                    }
                    else
                    {
                        row.GroupIndex = (int)RazerHidMappingGroup.Keep;
                    }
                    row.SoftwareMacroId = profileSwitch!.Id;
                    row.LoadedOptionIndex = row.OptionIndex;
                    row.CurrentActionText = switchRequest.Kind == ProfileSwitchKind.Specific
                        ? AppStrings.FormatText("RazerMappingSoftwareProfileApplied", switchRequest.TargetName!)
                        : RazerMappingActionNames.SoftwareProfileNavigationName(switchRequest.Kind);
                }

                var shortcutIndex = -1;
                var shortcutKnown = false;
                if (profileSwitch is null && softwareTrigger is not null &&
                    (LayerIndex == 0 || _canObserveHyperShiftLayer) &&
                    FindShortcutMacro(softwareTrigger, LayerIndex == 1, id) is { } shortcutMacro &&
                    SoftwareShortcutCatalog.ActionOf(shortcutMacro.Id) is { } shortcut)
                {
                    shortcutKnown = true;
                    shortcutIndex = SoftwareShortcutCatalog.IndexOf(shortcut.Id);
                    var canAssign = RazerSoftwareMacroAssignmentPolicy.CanAssign(softwareTrigger, _productId);
                    var chordRow = canAssign && SoftwareChordShortcutCatalog.TryParseMacroId(
                            shortcut.MacroId, out var modifierMask, out var hidUsage) &&
                        row.UseSoftwareChord(modifierMask, hidUsage);
                    if (!chordRow)
                    {
                        row.GroupIndex = (int)(canAssign ? RazerHidMappingGroup.WindowsShortcut : RazerHidMappingGroup.Keep);
                        if (canAssign) row.OptionIndex = shortcutIndex;
                    }
                    row.SoftwareMacroId = shortcut.MacroId;
                    row.LoadedOptionIndex = row.OptionIndex;
                    row.CurrentActionText = canAssign
                        ? row.SelectedActionText
                        : $"{RazerMappingActionNames.Localize(shortcut.Name)} · {AppStrings.Text("RazerMappingMacroSoftwareUnavailable")}";
                }

                var softwareMacroIndex = -1;
                // A host remap leaves the key self-mapped and binds a native button
                // macro to it; show the target button rather than the raw self-map.
                var nativeMouseIndex = -1;
                if (profileSwitch is null && !shortcutKnown &&
                    softwareTrigger is not null &&
                    (LayerIndex == 0 || _canObserveHyperShiftLayer) &&
                    IsHostRemapAssignment(assignment, id, softwareTrigger) &&
                    FindNativeMouseMacro(softwareTrigger, LayerIndex == 1, id) is { } nativeMacro &&
                    NativeMouseButtonCatalog.ActionOf(nativeMacro.Id) is { } native &&
                    (UsesLegacyMouseSoftwareMapping
                        ? _catalog.Decode(RazerHidMappingFunctions.ButtonCode, [(byte)native.Button])?.OptionIndex ?? -1
                        : RazerHidMappingActions.MouseButtonOptionIndex((byte)native.Button)) is var nativeOption &&
                    nativeOption >= 0)
                {
                    nativeMouseIndex = nativeOption;
                    var canAssign = RazerSoftwareMacroAssignmentPolicy.CanAssign(softwareTrigger, _productId);
                    row.GroupIndex = (int)(canAssign ? RazerHidMappingGroup.MouseButton : RazerHidMappingGroup.Keep);
                    if (canAssign) row.OptionIndex = nativeOption;
                    row.SoftwareMacroId = nativeMacro.Id;
                    row.LoadedOptionIndex = nativeOption;
                    // The dropdown and the "current" line must agree: the key calls
                    // the target button's native function.
                    var actionText = DescribeAssignment(
                        RazerHidMappingFunctions.ButtonCode, [(byte)native.Button]);
                    row.CurrentActionText = canAssign
                        ? actionText
                        : $"{actionText} · {AppStrings.Text("RazerMappingMacroSoftwareUnavailable")}";
                }

                if (profileSwitch is null && !shortcutKnown &&
                    nativeMouseIndex < 0 &&
                    softwareTrigger is not null &&
                    (LayerIndex == 0 || _canObserveHyperShiftLayer))
                {
                    softwareMacroIndex = RazerSoftwareMacroTriggerMatcher.FindIndex(
                        _localMacros, softwareTrigger, LayerIndex == 1, out var triggerMode, id);
                    if (softwareMacroIndex >= 0)
                    {
                        var softwareMacro = _localMacros[softwareMacroIndex];
                        var softwareTriggerDefinition = RazerSoftwareMacroTriggerMatcher.FindTrigger(
                            softwareMacro, softwareTrigger, LayerIndex == 1, id);
                        // Keep a disabled binding visible without making it a pending write
                        // or blocking a save of unrelated keys.
                        var active = softwareMacro.Enabled && row.CanUseSoftwareMacro;
                        row.GroupIndex = (int)(active ? RazerHidMappingGroup.Macro : RazerHidMappingGroup.Keep);
                        if (active)
                        {
                            row.MacroTargetIndex = (int)MacroExecutionTarget.Software;
                            row.OptionIndex = softwareMacroIndex;
                        }
                        row.SoftwareTriggerModeIndex = SoftwareTriggerModeIndex(triggerMode);
                        row.ExecutionModeIndex =
                            (int)softwareMacro.EffectivePlaybackMode(softwareTriggerDefinition);
                        row.ExecutionRepeatCount =
                            softwareMacro.EffectiveRepeatCount(softwareTriggerDefinition);
                        row.SoftwareMacroId = softwareMacro.Id;
                        row.MarkSoftwareModeLoaded();
                        row.LoadedOptionIndex = softwareMacroIndex;
                        row.CurrentActionText = !softwareMacro.Enabled
                            ? AppStrings.FormatText("RazerMappingMacroDisabled", softwareMacro.Name)
                            : row.CanUseSoftwareMacro
                            ? AppStrings.FormatText("RazerMappingMacroSoftwareApplied", softwareMacro.Name)
                            : $"{softwareMacro.Name} · {AppStrings.Text("RazerMappingMacroSoftwareUnavailable")}";
                    }
                }

                UpdateMacroValidation(row);
                UpdateMacroSlotWarning(row);
                if ((softwareMacroIndex >= 0 && _localMacros[softwareMacroIndex].Enabled ||
                    shortcutKnown || profileSwitch is not null) && assignmentIsOff == false &&
                    RazerSoftwareMacroAssignmentPolicy.CanAssign(softwareTrigger!, _productId) &&
                    RazerSoftwareMacroAssignmentPolicy.NeedsOff(softwareTrigger!))
                {
                    row.SetMacroSlotWarning(
                        AppStrings.Text("RazerMappingMacroAssignmentNotOff"));
                }
                rows.Add(row);
            }

            ReplaceRows(rows, _requestedButton ?? selectedButtonId);
            _editedFnKeys.Clear();
            RefreshProfileCycle();
            if (Mode == mode) _requestedButton = null;
            StartVisualLoad();
            _loaded = rows.Count > unreadable;
            if (_loaded) _readUnavailable = false;
            else if (rows.Count > 0 && unsupported == rows.Count)
            {
                MarkReadUnavailable();
            }
            _hasReadAnyLayer = true;
            var partialRead = unreadable > 0
                ? AppStrings.FormatText("RazerHidMappingReadCountPartial", rows.Count - unreadable,
                    rows.Count, unreadable)
                : string.Empty;
            ReadErrorText = lightingConflict
                ? partialRead + Environment.NewLine + AppStrings.Text("RazerHidLightingContention")
                : partialRead;
            ErrorText = ReadErrorText;
            StatusText = Rows.Count == 0
                ? AppStrings.Text("RazerHidMappingNoButtons")
                : UsesHostKeyboard ? AppStrings.FormatText("KeyboardSoftwareKeyCount", Rows.Count(row => row.IsAssignmentReadable))
                : unreadable > 0
                    ? partialRead
                    : _macrosAvailable
                        ? AppStrings.FormatText(
                            "RazerHidMappingReadCountWithMacros", Rows.Count, _slotChoices.Count)
                        : AppStrings.FormatText("RazerHidMappingReadCount", Rows.Count);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _loaded = false;
            MarkReadUnavailable(exception);
            ClearRows();
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            ReadErrorText = ErrorText;
            _log?.Invoke($"mapping read failed: {exception}");
        }
        finally
        {
            IsBusy = IsMappingOperationActive;
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    // Razer's 02A7 bundle marks the side key unRemappable ("Xbox Game Bar") and the
    // firmware rejects both 0x9E and 0x8D for id 0xD0, so it is a constant, not a row.
    internal static bool IsFixedSideKey(ushort productId, byte buttonId) =>
        productId == 0x02A7 && buttonId == 0xD0;

    private void MarkReadUnavailable(Exception exception)
    {
        if (exception is NotSupportedException)
        {
            MarkReadUnavailable();
        }
    }

    private void MarkReadUnavailable()
    {
        _readUnavailable = true;
        _transport.MarkMappingUnavailable();
    }
}
