using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private bool _isModTapBusy;
    private bool _modTapKnown;
    private bool _modTapEnabled;
    private bool _confirmedModTapEnabled;
    private byte? _modTapProfileId;
    private string _modTapStatusText = AppStrings.Text("RazerModTapReading");

    public Visibility ModTapVisibility => VisibleWhen(
        Has(RazerHidBackendCapability.ModTapRead) &&
        Has(RazerHidBackendCapability.ModTapWrite));

    public bool IsModTapBusy
    {
        get => _isModTapBusy;
        private set => SetBusy(ref _isModTapBusy, value, nameof(CanReadModTap), canWriteProperty: nameof(CanEditModTap));
    }

    public bool CanReadModTap =>
        Has(RazerHidBackendCapability.ModTapRead) && !IsModTapBusy;

    public bool CanEditModTap =>
        CanUse(RazerHidBackendCapability.ModTapWrite) &&
        Has(RazerHidBackendCapability.ModTapRead) &&
        _modTapKnown && !IsModTapBusy;

    public bool ModTapEnabled
    {
        get => _modTapEnabled;
        set => SetField(ref _modTapEnabled, value);
    }

    public string ModTapStatusText
    {
        get => _modTapStatusText;
        private set => SetField(ref _modTapStatusText, value);
    }

    public async Task LoadModTapAsync(CancellationToken cancellationToken = default)
    {
        if (!CanReadModTap) return;

        IsModTapBusy = true;
        try
        {
            await RefreshModTapCoreAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _modTapKnown = false;
            _modTapProfileId = null;
            ModTapStatusText = AppStrings.Text("RazerModTapUnavailable");
            HandleOptionalFailure(exception, RazerHidBackendCapability.ModTapRead);
        }
        finally
        {
            IsModTapBusy = false;
        }
    }

    // A bad assignment or a UI exception belongs to the card, not to the HID endpoint.
    private static bool IsModTapChannelFailure(Exception error) =>
        error is IOException or Win32Exception or UnauthorizedAccessException or RazerEndpointContentionException ||
        unchecked((uint)error.HResult) is 0x8007048F or 0x8007045D; // DEVICE_NOT_CONNECTED, IO_DEVICE

    private async Task RefreshModTapCoreAsync(CancellationToken cancellationToken)
    {
        var profileId = await _service.ResolveActiveProfileIdAsync(
            Connection, allowFallback: false, cancellationToken: cancellationToken);
        var layoutId = await _service.GetKeyboardLayoutIdAsync(Connection, cancellationToken);
        var keyIds = RazerKeyboardModTap.GetKeyIds(
            Connection.Definition.ProductId, layoutId);
        var table = await _service.GetAnalogKeyModTapAssignmentsAsync(
            Connection, profileId, keyIds, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (table.ClassId != profileId)
        {
            throw new InvalidDataException(
                "Mod Tap readback returned a different onboard profile.");
        }

        _modTapProfileId = profileId;
        _confirmedModTapEnabled = RazerKeyboardModTap.IsEnabled(table);
        _modTapKnown = true;
        ModTapEnabled = _confirmedModTapEnabled;
        ModTapStatusText = AppStrings.Text(
            _confirmedModTapEnabled ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
    }

    [ProfileSetting("keyboard.mod-tap", DeviceCategory.Keyboard, powerScoped: true)]
    public Task ApplyModTapAsync(CancellationToken cancellationToken = default) =>
        RunZoneWriteAsync(
            () => CanEditModTap,
            () => IsModTapBusy,
            value => IsModTapBusy = value,
            async () =>
            {
                var desired = ModTapEnabled;
                var editedSlot = _modTapProfileId;
                var previousEnabled = _confirmedModTapEnabled;
                var previousStatus = ModTapStatusText;
                var previousProfile = ReadProfile(settings => settings.Keyboard.ModTapEnabled);
                byte appliedProfile = 0;
                byte? appliedLayoutId = null;
                var wrote = false;
                IReadOnlyList<RazerAnalogModTapAssignment>? restoreAssignments = null;
                var reloadedSlot = false;
                try
                {
                    await _service.RunMappingModeSessionAsync(Connection, sessionToken =>
                        _service.RunExclusiveAsync(Connection, async token =>
                        {
                            var profileId = await _service.ResolveActiveProfileIdAsync(
                                Connection, allowFallback: false, cancellationToken: token);
                            if (editedSlot != profileId)
                            {
                                // The pending edit belongs to the slot this apply was
                                // prepared for. Writing it to the newly selected slot
                                // stores the wrong (previous) state there: the
                                // 2026-12-25 USBPcap shows a switch 3 -> 4 turning
                                // slot 4 off because desired was still the old draft.
                                // Cancel instead, reload the new slot and let the UI
                                // reflect what that slot actually holds.
                                _log?.Invoke(
                                    $"mod tap slot changed from {editedSlot?.ToString() ?? "null"} to {profileId}; " +
                                    "cancelling the pending edit and reloading the current slot.");
                                _modTapKnown = false;
                                await RefreshModTapCoreAsync(token);
                                reloadedSlot = true;
                                return;
                            }

                            var layoutId = await _service.GetKeyboardLayoutIdAsync(Connection, token);
                            appliedLayoutId = layoutId;
                            var keyIds = RazerKeyboardModTap.GetKeyIds(
                                Connection.Definition.ProductId, layoutId);
                            var current = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                Connection, profileId, keyIds, token);
                            if (current.ClassId != profileId)
                            {
                                throw new InvalidDataException(
                                    "Mod Tap readback returned a different onboard profile.");
                            }

                            var currentEnabled = RazerKeyboardModTap.IsEnabled(current);
                            _log?.Invoke(
                                $"mod tap apply: slot={profileId} loadedSlot={editedSlot?.ToString() ?? "null"} " +
                                $"current={(currentEnabled ? "on" : "off")} desired={(desired ? "on" : "off")}");
                            restoreAssignments = RazerKeyboardModTap.CreateTargetAssignments(
                                current, Connection.Definition.ProductId, layoutId, currentEnabled);
                            if (currentEnabled != desired)
                            {
                                var target = RazerKeyboardModTap.CreateTargetAssignments(
                                    current, Connection.Definition.ProductId, layoutId, desired);
                                try
                                {
                                    wrote = true;
                                    await _service.SetAnalogKeyModTapAssignmentsAsync(
                                        Connection, profileId, target, token,
                                        mirrorActiveSlot: true);
                                    var readback = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                        Connection, profileId, keyIds, token);
                                    if (readback.ClassId != profileId ||
                                        RazerKeyboardModTap.IsEnabled(readback) != desired ||
                                        !RazerKeyboardModTap.AreEquivalent(readback.Entries, target))
                                    {
                                        throw new InvalidDataException(
                                            "Mod Tap readback did not match the requested state.");
                                    }
                                }
                                catch (Exception failure)
                                {
                                    try
                                    {
                                        await _service.SetAnalogKeyModTapAssignmentsAsync(
                                            Connection, profileId, restoreAssignments, CancellationToken.None,
                                            mirrorActiveSlot: true);
                                        var restored = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                            Connection, profileId, keyIds, CancellationToken.None);
                                        if (restored.ClassId != profileId ||
                                            RazerKeyboardModTap.IsEnabled(restored) != currentEnabled)
                                        {
                                            throw new InvalidDataException(
                                                "Mod Tap restore readback did not match the previous state.");
                                        }
                                    }
                                    catch (Exception rollback)
                                    {
                                        _modTapKnown = false;
                                        throw new AggregateException(
                                            "Mod Tap apply and restore failed.", failure, rollback);
                                    }
                                    throw;
                                }
                            }
                            _modTapProfileId = profileId;
                            _modTapKnown = true;
                            appliedProfile = profileId;
                        }, sessionToken), cancellationToken, forWrite: true);

                    if (reloadedSlot)
                    {
                        // The slot changed: the pending edit was dropped and the new slot's state reloaded.
                        // This is not a device read failure — do not surface it as one.
                        return;
                    }

                    _confirmedModTapEnabled = desired;
                    ModTapEnabled = desired;
                    ModTapStatusText = AppStrings.Text(
                        desired ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
                    await SaveProfileAsync(
                        settings => settings.Keyboard.ModTapEnabled = desired,
                        settings => settings.Keyboard.ModTapEnabled = previousProfile,
                        () =>
                        {
                            _modTapEnabled = previousEnabled;
                            _confirmedModTapEnabled = previousEnabled;
                            ModTapStatusText = previousStatus;
                            OnPropertyChanged(nameof(ModTapEnabled));
                        },
                        wrote
                            ? async token =>
                            {
                                await _service.SetAnalogKeyModTapAssignmentsAsync(
                                    Connection, appliedProfile, restoreAssignments!, token,
                                    mirrorActiveSlot: true)
                                    .ConfigureAwait(false);
                                var restored = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                    Connection, appliedProfile,
                                    RazerKeyboardModTap.GetKeyIds(
                                        Connection.Definition.ProductId, appliedLayoutId), token)
                                    .ConfigureAwait(false);
                                if (restored.ClassId != appliedProfile ||
                                    RazerKeyboardModTap.IsEnabled(restored) != previousEnabled)
                                {
                                    throw new InvalidDataException(
                                        "Mod Tap restore readback did not match the previous state.");
                                }
                            }
                            : null,
                        cancellationToken);
                }
                catch
                {
                    if (_modTapProfileId == editedSlot)
                    {
                        _confirmedModTapEnabled = previousEnabled;
                        ModTapEnabled = previousEnabled;
                        ModTapStatusText = _modTapKnown ? previousStatus : AppStrings.Text("RazerModTapUnavailable");
                    }
                    throw;
                }
            },
            cancellationToken);

    /// <summary>
    /// Pointer boards keep the live working copy in slot 1. Switching the onboard
    /// profile only rewrites the pointer GUID; the new profile's assignments are not
    /// copied into slot 1, so the keyboard keeps acting on the old profile's values
    /// while the card (reading the profile slot) already shows the saved state.
    /// Copy the newly active profile's Mod Tap table into slot 1 (Synapse's capture
    /// does the same at a switch).
    /// </summary>
    private async Task SyncModTapWorkingCopyAsync(CancellationToken cancellationToken)
    {
        if (!Has(RazerHidBackendCapability.ModTapRead) || !Has(RazerHidBackendCapability.ModTapWrite) ||
            !_modTapKnown || _modTapProfileId is not { } slot || slot < 2 ||
            !RazerHidDeviceService.UsesOnboardProfilePointer(Connection.Definition.ProductId))
        {
            return;
        }

        // Never copy a stale slot's table into the working copy: the card must be
        // known and the slot must still be the profile the device reports as active.
        var active = await _service.GetActiveOnboardProfileIdAsync(Connection, cancellationToken);
        if (active != slot)
        {
            return;
        }

        var layoutId = await _service.GetKeyboardLayoutIdAsync(Connection, cancellationToken);
        var keyIds = RazerKeyboardModTap.GetKeyIds(Connection.Definition.ProductId, layoutId);
        var table = await _service.GetAnalogKeyModTapAssignmentsAsync(
            Connection, slot, keyIds, cancellationToken);
        if (table.ClassId != slot)
        {
            return;
        }

        _log?.Invoke(
            $"mod tap working copy sync: slot={slot} enabled={(RazerKeyboardModTap.IsEnabled(table) ? "on" : "off")}");
        await _service.SetAnalogKeyModTapAssignmentsAsync(
            Connection, slot, table.Entries, cancellationToken, mirrorActiveSlot: true);
    }
}
