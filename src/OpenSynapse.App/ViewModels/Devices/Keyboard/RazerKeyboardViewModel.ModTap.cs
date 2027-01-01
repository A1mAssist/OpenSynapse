using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private bool _modTapBusy;
    private bool _modTapKnown;
    private bool _modTapEnabled;
    private bool _confirmedModTapEnabled;
    private bool _modTapRefreshInFlight;
    private byte? _modTapProfileId;
    private RazerAnalogKeyModTapTable? _confirmedModTapTable;
    private string _modTapStatusText = AppStrings.Text("RazerModTapReading");

    private bool SupportsModTap =>
        RazerKeyboardService.SupportsModTap(_connection.ProductId);

    public Visibility ModTapVisibility =>
        SupportsModTap ? Visibility.Visible : Visibility.Collapsed;

    public bool IsModTapBusy
    {
        get => _modTapBusy;
        private set
        {
            if (!SetField(ref _modTapBusy, value)) return;
            OnPropertyChanged(nameof(CanReadModTap));
            OnPropertyChanged(nameof(CanEditModTap));
        }
    }

    public bool CanReadModTap => SupportsModTap && !IsModTapBusy;

    public bool CanEditModTap =>
        SupportsModTap && CanEdit && _modTapKnown && !IsModTapBusy;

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
        if (!SupportsModTap || IsModTapBusy)
        {
            return;
        }

        IsModTapBusy = true;
        try
        {
            var service = OpenService();
            var profileId = await service.ResolveModTapProfileIdAsync(cancellationToken)
                .ConfigureAwait(true);
            await ReadModTapStateAsync(service, profileId, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _modTapKnown = false;
            ModTapStatusText = AppStrings.Text("RazerModTapUnavailable");
            _diagnostic?.Invoke($"keyboard Mod Tap read failed: {exception.Message}");
        }
        finally
        {
            IsModTapBusy = false;
        }
    }

    internal async Task RefreshModTapAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsModTap || IsBusy || IsModTapBusy || _modTapRefreshInFlight)
        {
            return;
        }

        _modTapRefreshInFlight = true;
        try
        {
            var service = OpenService();
            var slot = await service.TryGetActiveOnboardProfileIdAsync(cancellationToken)
                .ConfigureAwait(true);
            if (slot is null || (_modTapKnown && _modTapProfileId == slot))
            {
                return;
            }

            var profileId = await service.ResolveModTapProfileIdAsync(cancellationToken)
                .ConfigureAwait(true);
            if (_modTapKnown && _modTapProfileId == profileId)
            {
                return;
            }
            await ReadModTapStateAsync(service, profileId, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"keyboard Mod Tap refresh failed: {exception.Message}");
        }
        finally
        {
            _modTapRefreshInFlight = false;
            OnPropertyChanged(nameof(CanEditModTap));
            OnPropertyChanged(nameof(CanReadModTap));
        }
    }

    private async Task ReadModTapStateAsync(
        RazerKeyboardService service,
        byte profileId,
        CancellationToken cancellationToken)
    {
        var table = await service.GetModTapAssignmentsAsync(profileId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _modTapProfileId = profileId;
        _confirmedModTapTable = table;
        _confirmedModTapEnabled = RazerKeyboardModTap.IsEnabled(table);
        _modTapKnown = true;
        _modTapEnabled = _confirmedModTapEnabled;
        ModTapStatusText = AppStrings.Text(
            _confirmedModTapEnabled ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
        OnPropertyChanged(nameof(ModTapEnabled));
        OnPropertyChanged(nameof(CanEditModTap));
    }

    [ProfileSetting("keyboard.mod-tap", DeviceCategory.Keyboard, powerScoped: true)]
    public async Task ApplyModTapAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsModTap || !_modTapKnown || IsModTapBusy)
        {
            return;
        }

        var desired = ModTapEnabled;
        var edit = CaptureKeyboardEdit();
        var previousEnabled = _confirmedModTapEnabled;
        var previousStatus = ModTapStatusText;
        byte appliedProfile = 0;
        var wrote = false;
        IReadOnlyList<RazerAnalogModTapAssignment>? restoreAssignments = null;
        var applied = await RunWriteResultAsync(async (service, token) =>
        {
            var profileId = await service.ResolveModTapProfileIdAsync(token).ConfigureAwait(false);
            if (_modTapProfileId != profileId)
            {
                throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
            }

            var current = await service.GetModTapAssignmentsAsync(profileId, token)
                .ConfigureAwait(false);
            if (!edit.IsCurrent()) throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
            var currentEnabled = RazerKeyboardModTap.IsEnabled(current);
            restoreAssignments = RazerKeyboardModTap.CreateTargetAssignments(
                current, _connection.ProductId, layoutId: null, currentEnabled);
            if (currentEnabled != desired)
            {
                var target = RazerKeyboardModTap.CreateTargetAssignments(
                    current, _connection.ProductId, layoutId: null, desired);
                try
                {
                    wrote = true;
                    await service.SetModTapAssignmentsAsync(profileId, target, token)
                        .ConfigureAwait(false);
                    var readback = await service.GetModTapAssignmentsAsync(profileId, token)
                        .ConfigureAwait(false);
                    if (RazerKeyboardModTap.IsEnabled(readback) != desired ||
                        !RazerKeyboardModTap.AreEquivalent(readback.Entries, target))
                    {
                        throw new InvalidDataException(
                            "Mod Tap readback did not match the requested state.");
                    }
                    if (edit.IsCurrent()) _confirmedModTapTable = readback;
                }
                catch (Exception failure)
                {
                    if (!edit.IsCurrent()) throw;
                    try
                    {
                        await service.SetModTapAssignmentsAsync(
                            profileId, restoreAssignments, CancellationToken.None)
                            .ConfigureAwait(false);
                        var restored = await service.GetModTapAssignmentsAsync(
                            profileId, CancellationToken.None).ConfigureAwait(false);
                        if (RazerKeyboardModTap.IsEnabled(restored) != currentEnabled)
                        {
                            throw new InvalidDataException(
                                "Mod Tap restore readback did not match the previous state.");
                        }
                        if (edit.IsCurrent()) _confirmedModTapTable = restored;
                    }
                    catch (Exception rollback)
                    {
                        if (edit.IsCurrent()) _modTapKnown = false;
                        throw new InvalidOperationException(
                            "Mod Tap apply and restore failed.",
                            new AggregateException(failure, rollback));
                    }
                    throw;
                }
            }
            else
            {
                if (edit.IsCurrent()) _confirmedModTapTable = current;
            }
            appliedProfile = profileId;
        }, cancellationToken, edit.IsCurrent).ConfigureAwait(true);
        if (!applied)
        {
            if (!edit.IsCurrent()) return;
            _modTapEnabled = previousEnabled;
            _confirmedModTapEnabled = previousEnabled;
            ModTapStatusText = previousStatus;
            OnPropertyChanged(nameof(ModTapEnabled));
            OnPropertyChanged(nameof(CanEditModTap));
            return;
        }

        if (edit.IsCurrent())
        {
            _confirmedModTapEnabled = desired;
            ModTapEnabled = desired;
            ModTapStatusText = AppStrings.Text(desired ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
        }
        await SaveKeyboardSettingAsync(
            edit,
            settings => settings.ModTapEnabled = desired,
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
                    await RunWriteResultAsync(async (service, restoreToken) =>
                    {
                        await service.SetModTapAssignmentsAsync(
                            appliedProfile, restoreAssignments!, restoreToken)
                            .ConfigureAwait(false);
                        var restored = await service.GetModTapAssignmentsAsync(
                            appliedProfile, restoreToken).ConfigureAwait(false);
                        if (RazerKeyboardModTap.IsEnabled(restored) != previousEnabled)
                        {
                            throw new InvalidDataException(
                                "Mod Tap restore readback did not match the previous state.");
                        }
                    }, token, edit.IsCurrent).ConfigureAwait(false);
                }
                : null,
            cancellationToken).ConfigureAwait(true);
        if (edit.IsCurrent()) OnPropertyChanged(nameof(CanEditModTap));
    }

    private async Task ApplyPersistedModTapAsync(
        bool enabled,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        if (!SupportsModTap)
        {
            return;
        }

        try
        {
            var service = OpenService();
            var profileId = await service.ResolveModTapProfileIdAsync(cancellationToken)
                .ConfigureAwait(false);
            var current = await service.GetModTapAssignmentsAsync(profileId, cancellationToken)
                .ConfigureAwait(false);
            var currentEnabled = RazerKeyboardModTap.IsEnabled(current);
            if (currentEnabled != enabled)
            {
                var restore = RazerKeyboardModTap.CreateTargetAssignments(
                    current, _connection.ProductId, layoutId: null, currentEnabled);
                var target = RazerKeyboardModTap.CreateTargetAssignments(
                    current, _connection.ProductId, layoutId: null, enabled);
                try
                {
                    await service.SetModTapAssignmentsAsync(profileId, target, cancellationToken)
                        .ConfigureAwait(false);
                    var readback = await service.GetModTapAssignmentsAsync(
                        profileId, cancellationToken).ConfigureAwait(false);
                    if (RazerKeyboardModTap.IsEnabled(readback) != enabled ||
                        !RazerKeyboardModTap.AreEquivalent(readback.Entries, target))
                    {
                        throw new InvalidDataException(
                            "Mod Tap readback did not match the persisted profile.");
                    }
                    _confirmedModTapTable = readback;
                }
                catch (Exception failure)
                {
                    try
                    {
                        await service.SetModTapAssignmentsAsync(
                            profileId, restore, CancellationToken.None).ConfigureAwait(false);
                        var restored = await service.GetModTapAssignmentsAsync(
                            profileId, CancellationToken.None).ConfigureAwait(false);
                        if (RazerKeyboardModTap.IsEnabled(restored) != currentEnabled)
                        {
                            throw new InvalidDataException(
                                "Mod Tap restore readback did not match the previous state.");
                        }
                        _confirmedModTapTable = restored;
                    }
                    catch (Exception rollback)
                    {
                        _modTapKnown = false;
                        throw new InvalidOperationException(
                            "Mod Tap profile apply and restore failed.",
                            new AggregateException(failure, rollback));
                    }
                    throw;
                }
            }
            else
            {
                _confirmedModTapTable = current;
            }

            _modTapProfileId = profileId;
            _confirmedModTapEnabled = enabled;
            _modTapKnown = true;
            _modTapEnabled = enabled;
            ModTapStatusText = AppStrings.Text(
                enabled ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
            OnPropertyChanged(nameof(ModTapEnabled));
            OnPropertyChanged(nameof(CanEditModTap));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception) ||
            exception is AggregateException)
        {
            var message = $"profile keyboard.mod-tap: {exception.Message}";
            _diagnostic?.Invoke(message);
            errors?.Add(message);
        }
    }
}
