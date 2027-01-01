using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    internal Func<KeyboardProfileSettings?>? AnalogHostProfile { get; init; }

    private sealed record AnalogTarget(byte Mode, byte? Slot, KeyboardProfileSettings? Profile)
    {
        internal int? ProfileSlot { get; } = Profile?.MappingOnboardProfileId;
        internal IReadOnlyList<ButtonMappingProfile>? Mappings { get; } = Profile?.ButtonMappings;
    }

    private AnalogTarget? _analogTarget;
    private bool IsAnalogV1Keyboard => _productId == RazerAnalogHostOptions.ProductId;
    private bool IsActuationButton(byte id) =>
        (!IsAnalogV1Keyboard || id != 59) && RazerHidDeviceService.IsAnalogMappingKey(_productId, id);

    private static InvalidOperationException AnalogTargetChanged() =>
        new(AppStrings.Text("MappingAnalogProfileChanged"));

    private async Task<AnalogTarget?> ReadAnalogTargetAsync(byte mode, CancellationToken token)
    {
        if (!IsAnalogV1Keyboard) return null;
        _analogTarget = null;
        var profile = AnalogHostProfile?.Invoke();
        if (AnalogHostProfile is not null && profile is null) return null;
        byte? slot = null;
        if (_transport.SupportsMappingProfileSlots)
        {
            try { slot = await _transport.GetActiveMappingProfileIdAsync(token).ConfigureAwait(true); }
            catch (Exception error) when (IsExpected(error))
            {
                _log?.Invoke($"Analog keyboard slot unavailable: {error.Message}");
            }
            if (slot is null or 0 || profile?.MappingOnboardProfileId is { } bound && bound != slot) return null;
        }
        return new(mode, slot, profile);
    }

    internal void VerifyAnalogTarget(int? slot)
    {
        if (!_loaded || _analogTarget is not { } target || target.Mode != Mode || target.Slot != slot ||
            !ReferenceEquals(target.Profile, AnalogHostProfile?.Invoke()) ||
            target.ProfileSlot != target.Profile?.MappingOnboardProfileId ||
            !ReferenceEquals(target.Mappings, target.Profile?.ButtonMappings))
            throw AnalogTargetChanged();
    }

    internal void OnMappingSnapshotSaved(KeyboardProfileSettings source, KeyboardProfileSettings target, int? slot)
    {
        // An ordinary remap replaces the table and can promote a global owner to a device override.
        if (_analogTarget is { } snapshot && ReferenceEquals(snapshot.Profile, source) &&
            snapshot.Slot == slot && ReferenceEquals(target, AnalogHostProfile?.Invoke()))
            _analogTarget = new(snapshot.Mode, snapshot.Slot, target);
    }

    private static byte? AnalogButton(ButtonMappingProfile item) =>
        RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(RazerAnalogHostOptions.ProductId,
            item.ButtonId, item.Extra, out var button) ? button : null;

    private void ConfigureRowActuation(RazerHidMappingRowViewModel row, RazerAnalogActuation? value, AnalogTarget? target)
    {
        if (IsAnalogV1Keyboard && !IsActuationButton(row.ButtonId)) return;
        row.ConfigureActuation(_productId, value, _canWrite && (!IsAnalogV1Keyboard || target is not null));
        if (target is not { Mode: 0, Profile: not null } || !row.Actuation.HasValue) return;
        var saved = target.Mappings?.FirstOrDefault(item => (item.Mode ?? 0) == 0 && AnalogButton(item) == row.ButtonId);
        row.LoadAnalogHost(saved?.AnalogHost ?? default);
    }

    private sealed record AnalogEdit(AnalogTarget Target, RazerHidMappingRowViewModel Editor,
        Dictionary<byte, RazerAnalogActuation> Original, Dictionary<byte, RazerAnalogHostOptions> Options,
        List<(byte Button, byte Layer)> Capture);

    private AnalogEdit? CaptureAnalogEdit(IReadOnlyList<byte> buttons, byte mode,
        RazerHidMappingRowViewModel? editor, bool allKeys)
    {
        if (!IsAnalogV1Keyboard) return null;
        if (_analogTarget is not { } target || target.Mode != mode || editor is null) throw AnalogTargetChanged();
        VerifyAnalogTarget(target.Slot);

        // Freeze the draft before the first asynchronous read. Bulk edits never copy
        // the current key's secondary output, even to the current key itself.
        var edit = new AnalogEdit(target, editor, [], [], []);
        var keys = Rows.Where(row => IsActuationButton(row.ButtonId)).ToDictionary(row => row.ButtonId);
        foreach (var button in buttons)
        {
            if (!keys.TryGetValue(button, out var row) || !row.IsAssignmentReadable || row.Actuation is not { } band)
                throw new InvalidDataException(AppStrings.Text("MappingActuationReadRequired"));
            edit.Original.Add(button, band);
            if (mode == 0 && target.Profile is not null)
                edit.Options.Add(button, editor.ReadAnalogHost(allKeys || buttons.Count > 1 ? row.SavedAnalogHost : null));
        }

        var enabled = RazerAnalogHostSessions.IsEnabled(target.Profile);
        if (!edit.Options.Values.Any(options => options != default) &&
            !(enabled && target.Mappings!.Any(item => item.AnalogHost.GetValueOrDefault() != default &&
                AnalogButton(item) is { } id && !edit.Options.ContainsKey(id)))) return edit;

        // Driver mode owns the whole keyboard. First activation needs both live layers;
        // an existing host table can also be missing keys or an entire layer.
        var covered = buttons.Select(button => (button, mode)).ToHashSet();
        if (enabled && target.ProfileSlot == target.Slot)
            foreach (var item in target.Mappings!)
                if (item is { FunctionId: not null, AnalogActuationThreshold: not null, AnalogReleaseThreshold: not null } &&
                    AnalogButton(item) is { } button)
                    covered.Add((button, item.Mode ?? 0));
        foreach (var row in keys.Values)
        {
            if (!row.IsAssignmentReadable || !row.Actuation.HasValue)
                throw new InvalidDataException(AppStrings.Text("MappingActuationReadRequired"));
            for (byte layer = 0; layer <= (_transport.SupportsHyperShift ? 1 : 0); layer++)
                if (!covered.Contains((row.ButtonId, layer))) edit.Capture.Add((row.ButtonId, layer));
        }
        return edit;
    }

    private async Task VerifyAnalogEditAsync(AnalogEdit edit, CancellationToken token)
    {
        var slot = edit.Target.Slot.HasValue ? await _transport.GetActiveMappingProfileIdAsync(token) : null;
        if (!ReferenceEquals(edit.Target, _analogTarget) || edit.Editor != SelectedRow) throw AnalogTargetChanged();
        VerifyAnalogTarget(slot);
    }

    private void AcceptAnalogSave(AnalogEdit edit, IReadOnlyList<ButtonMappingProfile> updates)
    {
        var target = edit.Target;
        var current = AnalogHostProfile?.Invoke();
        // A first save can promote the inherited global table to a device override.
        // Do not rebind a stale editor to an unrelated profile after the await.
        if (target.Slot.HasValue && current?.MappingOnboardProfileId is { } bound && bound != target.Slot ||
            !ReferenceEquals(current, target.Profile) && !updates.All(update =>
                current?.ButtonMappings?.Any(item => AnalogButton(item) == update.ButtonId && item.Mode == update.Mode &&
                    item.AnalogHost.GetValueOrDefault() == update.AnalogHost.GetValueOrDefault() &&
                    item.AnalogActuationThreshold == update.AnalogActuationThreshold &&
                    item.AnalogReleaseThreshold == update.AnalogReleaseThreshold) == true))
        {
            _analogTarget = null;
            throw AnalogTargetChanged();
        }
        _analogTarget = new(target.Mode, target.Slot, current);
    }

    public Task ApplyActuationAsync(bool allKeys = false, CancellationToken cancellationToken = default)
    {
        if (IsBusy || _readStarting != 0 || !_canWrite || !_loaded ||
            SelectedRow is not { CanEditActuation: true } selected || !Rows.Contains(selected)) return Task.CompletedTask;
        var targets = allKeys ? Rows.Where(row => IsActuationButton(row.ButtonId)).ToArray() : [selected];
        return ApplyActuationToKeysAsync(targets.Select(row => row.ButtonId).ToArray(), Mode,
            selected.ActuationMillimeters, cancellationToken, selected, allKeys);
    }

    internal async Task<bool> ApplyActuationToKeysAsync(IReadOnlyList<byte> buttons, byte mode,
        double millimeters, CancellationToken cancellationToken = default,
        RazerHidMappingRowViewModel? editor = null, bool allKeys = false)
    {
        if (IsBusy || IsMappingOperationActive || _readStarting != 0 || !_canWrite || buttons.Count == 0 ||
            CanEditActiveOnboardProfile?.Invoke() == false) return false;
        if (editor is not null && (!_loaded || mode != Mode || !editor.CanEditActuation ||
            editor != SelectedRow || !Rows.Contains(editor) || !buttons.Contains(editor.ButtonId))) return false;
        if (_mappingProfileSaver is null)
        {
            ErrorText = AppStrings.Text("MacroSaveFailed");
            return false;
        }
        buttons = buttons.Distinct().ToArray();
        var backups = new List<(byte Button, RazerAnalogActuation Value)>();
        var mappings = new List<ButtonMappingProfile>();
        AnalogEdit? edit = null;
        var attempted = 0;
        var saved = false;
        IsMappingOperationActive = true;
        IsBusy = true;
        foreach (var row in Rows) row.SetActuationBusy(true);
        try
        {
            ErrorText = string.Empty;
            StatusText = string.Empty;
            var value = RazerAnalogActuationCatalog.Create(_productId, millimeters);
            edit = CaptureAnalogEdit(buttons, mode, editor, allKeys);
            Task WriteAsync(CancellationToken ct) => _transport.RunInMappingModeAsync(async token =>
            {
                if (UsesPresetPointer) await VerifyEditorSlotAsync(token);
                var table = await _transport.GetActuationsAsync(buttons, token)
                    .ConfigureAwait(true);
                foreach (var button in buttons)
                {
                    var assignment = await _transport.GetAssignmentAsync(button, mode, token).ConfigureAwait(true);
                    var actual = assignment.Actuation ?? (table.TryGetValue(button, out var band) ? band : (RazerAnalogActuation?)null)
                        ?? throw new InvalidDataException(AppStrings.Text("MappingActuationReadRequired"));
                    if (edit is not null && edit.Original[button] != actual) throw AnalogTargetChanged();
                    // A host-only edit must not re-quantize the firmware's raw make/break band.
                    var desired = edit is not null && RazerAnalogActuationCatalog.ToMillimeters(_productId, actual.Press) == millimeters
                        ? actual : value;
                    if (edit is null || desired != actual) backups.Add((button, actual));
                    var mapping = ToProfileMapping(button, mode, assignment with { Actuation = desired });
                    if (edit is not null && edit.Options.TryGetValue(button, out var options))
                    {
                        try { _ = options.ForKey(button, desired); }
                        catch (InvalidDataException) { throw new InvalidDataException(AppStrings.Text("MappingAnalogInvalid")); }
                        mapping.AnalogHost = options;
                    }
                    mappings.Add(mapping);
                }
                if (edit is not null)
                {
                    foreach (var (button, layer) in edit.Capture)
                    {
                        var other = await _transport.GetAssignmentAsync(button, layer, token).ConfigureAwait(true);
                        if (other.Actuation is not { } band)
                            throw new InvalidDataException(AppStrings.Text("MappingActuationReadRequired"));
                        RazerAnalogActuationCatalog.Validate(_productId, band);
                        mappings.Add(ToProfileMapping(button, layer, other));
                    }
                    await VerifyAnalogEditAsync(edit, token).ConfigureAwait(true);
                }
                foreach (var (button, _) in backups)
                {
                    // A device may accept the write and fail its readback.
                    token.ThrowIfCancellationRequested();
                    attempted++;
                    await _transport.SetActuationAsync(button, mode, value, token).ConfigureAwait(true);
                }
            }, ct, forWrite: true);
            if (edit?.Target.Slot is { } slot)
                await _transport.RunInMappingProfileAsync(slot, WriteAsync, cancellationToken).ConfigureAwait(true);
            else
                await WriteAsync(cancellationToken).ConfigureAwait(true);
            if (edit is not null) await VerifyAnalogEditAsync(edit, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            await _mappingProfileSaver(mappings, cancellationToken).ConfigureAwait(true);
            saved = true;
            if (!IsProfileEditCurrent) return true;
            if (edit is not null) AcceptAnalogSave(edit, mappings);
            // Extra rows were captured for the runtime, not edited. Keep their UI drafts.
            foreach (var mapping in mappings.Take(buttons.Count))
            {
                var row = Rows.FirstOrDefault(item => item.ButtonId == mapping.ButtonId);
                if (mapping.AnalogHost is { } options) row?.LoadAnalogHost(options);
                row?.ConfigureActuation(_productId,
                    new(mapping.AnalogActuationThreshold!.Value, mapping.AnalogReleaseThreshold!.Value));
            }
            if (_mappingCompletedAsync is not null) await _mappingCompletedAsync(cancellationToken).ConfigureAwait(true);
            if (_afterApplyAsync is not null) await _afterApplyAsync(cancellationToken).ConfigureAwait(true);
            if (IsProfileEditCurrent) StatusText = AppStrings.FormatText("RazerHidMappingSavedCount", buttons.Count);
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException or OperationCanceledException)
        {
            if (IsProfileEditCurrent) ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping actuation save failed: {exception}");
            return false;
        }
        finally
        {
            if (!saved && IsProfileEditCurrent)
            {
                if (edit is not null && edit.Options.Count > 0)
                    edit.Editor.LoadAnalogHost(edit.Editor.SavedAnalogHost);
                foreach (var backup in backups.Take(attempted).Reverse())
                {
                    using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        Task RestoreAsync(CancellationToken ct) =>
                            _transport.SetActuationAsync(backup.Button, mode, backup.Value, ct);
                        if ((UsesPresetPointer ? _editorSlot : edit?.Target.Slot) is { } slot)
                        {
                            if (await _transport.GetActiveMappingProfileIdAsync(restore.Token) != slot)
                            {
                                _analogTarget = null;
                                ErrorText = AppStrings.Text("MappingAnalogProfileChanged");
                                break;
                            }
                            await _transport.RunInMappingProfileAsync(slot, RestoreAsync, restore.Token).ConfigureAwait(true);
                        }
                        else await RestoreAsync(restore.Token).ConfigureAwait(true);
                        if (IsProfileEditCurrent) Rows.FirstOrDefault(row => row.ButtonId == backup.Button)?.ConfigureActuation(_productId, backup.Value);
                    }
                    catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException or OperationCanceledException)
                    {
                        if (edit is not null) _analogTarget = null;
                        if (IsProfileEditCurrent) ErrorText += Environment.NewLine + MappingErrorText(exception);
                        _log?.Invoke($"actuation restore button={backup.Button}: {exception}");
                    }
                }
            }
            foreach (var row in Rows) row.SetActuationBusy(false);
            IsBusy = false;
            IsMappingOperationActive = false;
        }
    }
}
