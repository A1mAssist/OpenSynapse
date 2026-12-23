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
                try
                {
                    await _service.RunExclusiveAsync(Connection, async token =>
                    {
                        var profileId = await _service.ResolveActiveProfileIdAsync(
                            Connection, allowFallback: false, cancellationToken: token);
                        if (editedSlot != profileId)
                        {
                            _modTapKnown = false;
                            await RefreshModTapCoreAsync(token);
                            throw new InvalidOperationException(
                                AppStrings.Text("SettingAutoApplyCancelled"));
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
                        appliedProfile = profileId;
                    }, cancellationToken);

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
}
