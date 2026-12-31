using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private DateTimeOffset _nextActiveProfileRead;
    private bool _activeProfileRefreshing;
    private bool _profileReadoutsPending;

    private async Task<bool> LoadKeyboardProfileCardsAsync(bool syncWorkingCopy, CancellationToken token)
    {
        if (!IsKeyboard) return true;
        await LoadGameModeAsync(token);
        await LoadAnalogKeyAsync(token);
        if (!Has(RazerHidBackendCapability.ModTapRead)) return true;
        if (IsModTapBusy) return false;
        await LoadModTapAsync(syncWorkingCopy, token);
        token.ThrowIfCancellationRequested();
        return _modTapKnown && _modTapProfileId == ActiveOnboardProfileId;
    }

    internal async Task RefreshActiveOnboardProfileAsync(
        CancellationToken cancellationToken = default, bool force = false)
    {
        if (_disposed != 0 || !IsReady || RequiresRescan || _activeProfileRefreshing || IsOnboardProfileBusy ||
            IsBasicBusy || IsAnalogKeyBusy || IsModTapBusy || IsDpiBusy || IsDpiStagesBusy || _mapping?.IsBusy == true ||
            !CanUse(RazerHidBackendCapability.OnboardProfileRead) ||
            (!force && (OnboardMaxProfiles == 1 && !IsAnalogKeypad || DateTimeOffset.UtcNow < _nextActiveProfileRead)))
            return;

        _activeProfileRefreshing = true;
        _nextActiveProfileRead = DateTimeOffset.UtcNow.AddSeconds(2);
        var profileChanged = false;
        try
        {
            await _service.RunExclusiveAsync(Connection, async token =>
            {
                var active = await _service.GetActiveOnboardProfileIdAsync(Connection, token);
                if (active == 0)
                {
                    if (_activeOnboardProfileKnown && RazerHidDeviceService.UsesOnboardProfilePointer(Connection.Definition.ProductId))
                    {
                        _activeOnboardProfileKnown = false;
                        ActiveOnboardProfileId = 0;
                        SelectedOnboardProfileIndex = -1;
                    }
                    return;
                }
                if (!_profileReadoutsPending && _activeOnboardProfileKnown && active == ActiveOnboardProfileId)
                {
                    // The profile card can have seen the new slot before the trigger editor did.
                    if (!IsAnalogKeypad && _analogKeyLayout is not null && _analogKeyProfileId != active && CanReadAnalogSnapTap)
                        await LoadAnalogKeyAsync(token);
                    if (IsAnalogKeypad && _analogKeymap is { } map &&
                        await _service.GetActiveKeypadKeymapAsync(Connection, active, token) != map)
                    {
                        _analogKeyLayoutLoaded = false;
                        foreach (var key in _analogKeyKeys) key.HasTriggerReadback = false;
                        _analogSelectionRevision++;
                        _analogSelectionBaseline = null;
                        await LoadAnalogKeyAsync(token);
                        if (_mapping is { IsLoaded: true }) await LoadMappingAsync(token);
                    }
                    // Recover an optional read without syncing the firmware working copy.
                    if (!_wirelessIdle && !_slowCardsLoading && CanReadModTap &&
                        (!_modTapKnown || _modTapProfileId != active) && DateTimeOffset.UtcNow >= _nextModTapRead)
                        await LoadModTapAsync(token);
                    return;
                }

                profileChanged = active != ActiveOnboardProfileId;
                var retryingReadouts = _profileReadoutsPending;
                // Update the edit context first so queued edits for the previous slot are cancelled.
                ActiveOnboardProfileId = active;
                _activeOnboardProfileKnown = true;
                _profileReadoutsPending = true;
                IsOnboardProfileBusy = true;
                try
                {
                    var index = IndexOfOnboardProfile(active);
                    if (index >= 0)
                    {
                        SelectedOnboardProfileIndex = index;
                        OnPropertyChanged(nameof(ActiveOnboardProfileText));
                    }
                    else
                    {
                        await ReadOnboardProfilesAsync(token);
                    }
                    await LoadBasicStateAsync(token);
                    await LoadDpiStagesAsync(token);
                    var cardsLoaded = await LoadKeyboardProfileCardsAsync(profileChanged || retryingReadouts, token);
                    // The mapping table follows the active onboard slot. Only a real
                    // profile switch may re-enter 0x03; a pending retry must not.
                    if (profileChanged && _mapping is { IsLoaded: true })
                    {
                        await LoadMappingAsync(token);
                    }
                    token.ThrowIfCancellationRequested();
                    _profileReadoutsPending = !cardsLoaded || !_activeOnboardProfileKnown ||
                        !string.IsNullOrEmpty(ErrorText) || _mapping?.HasError == true;
                    if (_profileReadoutsPending) _nextActiveProfileRead = DateTimeOffset.UtcNow.AddSeconds(30);
                }
                finally
                {
                    IsOnboardProfileBusy = false;
                }
            }, cancellationToken);
            if (profileChanged)
            {
                // Smart dimming tracks the active onboard slot; re-read it outside
                // the exclusive section once the hardware profile switch is observed.
                await LoadSmartDimmingAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedOnboardProfileReadFailure(exception))
        {
            // A sleeping device or an unsupported optional read must not occupy every heartbeat.
            _nextActiveProfileRead = DateTimeOffset.UtcNow.AddSeconds(30);
            _log?.Invoke($"onboard-profile refresh pid={Connection.Definition.ProductId:X4}: {exception.Message}");
        }
        finally
        {
            _activeProfileRefreshing = false;
        }
    }

    private async Task<bool> IsOnboardEditCurrentAsync(byte expected, CancellationToken token)
    {
        if (expected == 0 || OnboardMaxProfiles == 1 ||
            !CanUse(RazerHidBackendCapability.OnboardProfileRead)) return true;
        var actual = await _service.GetActiveOnboardProfileIdAsync(Connection, token);
        if (actual == expected) return true;
        if (actual != 0)
        {
            ActiveOnboardProfileId = actual;
            _activeOnboardProfileKnown = true;
            _profileReadoutsPending = true;
        }
        return false;
    }
}
