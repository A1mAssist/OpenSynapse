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
    private RazerAnalogKeyModTapTable? _confirmedModTapTable;
    private string _modTapStatusText = AppStrings.Text("RazerModTapReading");

    public Visibility ModTapVisibility => VisibleWhen(
        Has(RazerHidBackendCapability.ModTapRead) &&
        Has(RazerHidBackendCapability.ModTapWrite));

    public bool IsModTapBusy
    {
        get => _isModTapBusy;
        private set
        {
            if (!SetField(ref _isModTapBusy, value)) return;
            OnPropertyChanged(nameof(CanReadModTap));
            OnPropertyChanged(nameof(CanEditModTap));
        }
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
        if (!Has(RazerHidBackendCapability.ModTapRead) || IsModTapBusy)
        {
            return;
        }

        IsModTapBusy = true;
        try
        {
            await RefreshModTapCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _modTapKnown = false;
            ModTapStatusText = LocalizeProtocolError(
                exception, RazerHidBackendCapability.ModTapRead);
            HandleOptionalFailure(exception, RazerHidBackendCapability.ModTapRead);
        }
        finally
        {
            IsModTapBusy = false;
            OnPropertyChanged(nameof(CanEditModTap));
            OnPropertyChanged(nameof(CanReadModTap));
        }
    }

    private async Task RefreshModTapCoreAsync(CancellationToken cancellationToken)
    {
        var profileId = await _service.ResolveActiveProfileIdAsync(
            Connection, allowFallback: false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var layoutId = await _service.GetKeyboardLayoutIdAsync(Connection, cancellationToken)
            .ConfigureAwait(false);
        var keyIds = RazerKeyboardModTap.GetKeyIds(
            Connection.Definition.ProductId, layoutId);
        var table = await _service.GetAnalogKeyModTapAssignmentsAsync(
            Connection, profileId, keyIds, cancellationToken).ConfigureAwait(false);
        if (table.ClassId != profileId)
        {
            throw new InvalidDataException(
                "Mod Tap readback returned a different onboard profile.");
        }

        _modTapProfileId = profileId;
        _confirmedModTapTable = table;
        _confirmedModTapEnabled = RazerKeyboardModTap.IsEnabled(table);
        _modTapKnown = true;
        ModTapEnabled = _confirmedModTapEnabled;
        ModTapStatusText = AppStrings.Text(
            _confirmedModTapEnabled ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
        OnPropertyChanged(nameof(CanEditModTap));
        OnPropertyChanged(nameof(CanReadModTap));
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
                            Connection, allowFallback: false, cancellationToken: token)
                            .ConfigureAwait(false);
                        if (_modTapProfileId != profileId)
                        {
                            await RefreshModTapCoreAsync(token).ConfigureAwait(false);
                            throw new InvalidOperationException(
                                AppStrings.Text("SettingAutoApplyCancelled"));
                        }

                        var layoutId = await _service.GetKeyboardLayoutIdAsync(Connection, token)
                            .ConfigureAwait(false);
                        appliedLayoutId = layoutId;
                        var keyIds = RazerKeyboardModTap.GetKeyIds(
                            Connection.Definition.ProductId, layoutId);
                        var current = await _service.GetAnalogKeyModTapAssignmentsAsync(
                            Connection, profileId, keyIds, token).ConfigureAwait(false);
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
                                    mirrorActiveSlot: true).ConfigureAwait(false);
                                var readback = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                    Connection, profileId, keyIds, token).ConfigureAwait(false);
                                if (readback.ClassId != profileId ||
                                    RazerKeyboardModTap.IsEnabled(readback) != desired ||
                                    !RazerKeyboardModTap.AreEquivalent(readback.Entries, target))
                                {
                                    throw new InvalidDataException(
                                        "Mod Tap readback did not match the requested state.");
                                }
                                _confirmedModTapTable = readback;
                            }
                            catch (Exception failure)
                            {
                                try
                                {
                                    await _service.SetAnalogKeyModTapAssignmentsAsync(
                                        Connection, profileId, restoreAssignments, CancellationToken.None,
                                        mirrorActiveSlot: true)
                                        .ConfigureAwait(false);
                                    var restored = await _service.GetAnalogKeyModTapAssignmentsAsync(
                                        Connection, profileId, keyIds, CancellationToken.None)
                                        .ConfigureAwait(false);
                                    if (restored.ClassId != profileId ||
                                        RazerKeyboardModTap.IsEnabled(restored) != currentEnabled)
                                    {
                                        throw new InvalidDataException(
                                            "Mod Tap restore readback did not match the previous state.");
                                    }
                                    _confirmedModTapTable = restored;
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
                        else
                        {
                            _confirmedModTapTable = current;
                        }
                        appliedProfile = profileId;
                    }, cancellationToken).ConfigureAwait(false);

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
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    _modTapEnabled = previousEnabled;
                    _confirmedModTapEnabled = previousEnabled;
                    ModTapStatusText = previousStatus;
                    OnPropertyChanged(nameof(ModTapEnabled));
                    OnPropertyChanged(nameof(CanEditModTap));
                    if (wrote && !_modTapKnown)
                    {
                        OnPropertyChanged(nameof(CanEditModTap));
                    }
                    throw;
                }
            },
            cancellationToken);
}
