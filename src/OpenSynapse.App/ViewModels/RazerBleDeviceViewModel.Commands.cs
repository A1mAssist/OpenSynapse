using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    private bool IsNaga => RazerNagaSideButtonResolver.IsNagaProduct(_device.ProductId, _device.Name);

    [ProfileSetting("ble.polling-rate", DeviceCategory.Mouse)]
    public Task ApplyPollingRateAsync(CancellationToken cancellationToken = default) =>
        ApplyPollingRateAsync(PollingRates[SelectedPollingIndex], cancellationToken);

    private Task<bool> ApplyPollingRateAsync(int hertz, CancellationToken cancellationToken) =>
        RunWriteAsync(
            (service, token) => service.SetPollingRateAsync(hertz, token),
            applied =>
            {
                _confirmedMousePolling = applied;
                SelectedPollingIndex = Math.Max(0, PollingRates.ToList().IndexOf(applied));
            },
            (applied, token) => PersistMouseAsync(mouse => mouse.PollingRateHertz = applied, token),
            async token => (await _service!.ReadStateAsync(token)).PollingHertz
                ?? throw new InvalidOperationException("The device did not report a polling rate."),
            (previous, token) => _service!.SetPollingRateAsync(previous, token),
            cancellationToken);

    [ProfileSetting("ble.dpi", DeviceCategory.Mouse)]
    public Task ApplyDpiAsync(CancellationToken cancellationToken = default) =>
        ApplyDpiAsync(((int)Math.Round(DpiX), (int)Math.Round(DpiY)), cancellationToken);

    private Task<bool> ApplyDpiAsync((int X, int Y) draft, CancellationToken cancellationToken)
    {
        if (_service is not { } service) return Task.FromResult(false);
        if (_confirmedMouseDpiProfileId is { } confirmedProfile && confirmedProfile != service.DpiProfileId)
            return Task.FromResult(false);
        byte? profileId = null;
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        if (_dpiStagesOnboardProfileId == service.DpiProfileId && _confirmedMouseDpiStages is { Stages.Count: 1 } single)
            return ApplyDpiStagesAsync(new(1, [single.Stages[0] with { X = draft.X, Y = draft.Y }]),
                _rememberedMouseDpiStages, cancellationToken);
        return RunWriteAsync(
            async (_, token) =>
            {
                profileId ??= await service.ResolveDpiProfileIdAsync(token);
                if (!TargetMatches()) throw new OperationCanceledException();
                return await service.SetDpiAsync(draft.X, draft.Y, profileId.Value, token);
            },
            applied =>
            {
                if (!TargetMatches())
                {
                    _confirmedMouseDpi = null;
                    _confirmedMouseDpiProfileId = null;
                    return;
                }
                _confirmedMouseDpi = applied;
                _confirmedMouseDpiProfileId = profileId;
                DpiX = applied.X;
                DpiY = applied.Y;
            },
            (applied, token) => !TargetMatches()
                ? throw new OperationCanceledException() : PersistMouseAsync(
                mouse =>
                {
                    mouse.DpiX = applied.X;
                    mouse.DpiY = applied.Y;
                },
                token),
            async token =>
            {
                profileId = await service.ResolveDpiProfileIdAsync(token);
                var dpi = await service.ReadDpiAsync(profileId.Value, token);
                return (dpi.X, dpi.Y);
            },
            (previous, token) => service.SetDpiAsync(previous.X, previous.Y, profileId!.Value, token),
            cancellationToken);

        bool TargetMatches() => ReferenceEquals(service, _service) && service.DpiProfileId == profileId &&
            ReferenceEquals(document, _getProfile?.Invoke()) && profileName == document?.ActiveProfileName;
    }

    public Task LoadLightingAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadLightingCoreAsync, cancellationToken);

    private async Task LoadLightingCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            ApplyLighting(await _service.ReadLightingAsync(cancellationToken));
            LightingStatusText = string.Empty;
            LightingVisibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException) LightingVisibility = Visibility.Collapsed;
            LightingStatusText = exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    [ProfileSetting("ble.lighting", DeviceCategory.Mouse)]
    public Task ApplyLightingAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            async (service, token) =>
            {
                var brightness = await service.SetBrightnessAsync(Brightness, token);
                var (flags, rate, colors) = BuildLightingPayload(
                    SelectedLightingEffect, LightingColor, SelectedLightingDirectionIndex);
                var state = await service.SetEffectAsync(
                    SelectedLightingEffect, flags, rate, colors, token);
                return state with { BrightnessPercent = brightness };
            },
            state =>
            {
                ApplyLighting(state);
            },
            async (state, token) =>
            {
                var saved = await PersistLightingAsync(BuildLightingProfile(), token);
                LightingStatusText = saved ? AppStrings.Text("BlackSharkSaved") : string.Empty;
                return saved;
            },
            token => _service!.ReadLightingAsync(token),
            RestoreLightingAsync,
            cancellationToken);

    public Task LoadMappingAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadMappingCoreAsync, cancellationToken);

    private async Task LoadMappingCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            if (_mapping is null)
            {
                _mapping = new RazerHidMappingViewModel(
                    new LifetimeMappingTransport(_service, _lifetime),
                    canWrite: true,
                    localMacros: _localMacros,
                    log: _diagnostic,
                    mappingProfileSaver: PersistMappingProfileAsync,
                    productId: RazerProductAliases.Canonical(_device.ProductId),
                    deviceKind: _service.IsKeyboard ? RazerMappingDeviceKind.Keyboard : RazerMappingDeviceKind.Mouse,
                    actionCatalog: _service.IsKeyboard ? new RazerKeyboardMappingActionCatalog(RazerProductAliases.Canonical(_device.ProductId)) :
                        IsNaga ? new RazerNagaMappingActionCatalog(_device.ProductId) : null,
                    softwareTriggerBinder: _softwareMacroBinder,
                    softwareTriggerClearer: _softwareMacroClearer,
                    softwareProfiles: () => _getProfile?.Invoke() is { } document
                        ? ProfileCatalog.GetNames(document)
                        : [],
                    systemMacros: _systemMacros,
                    softwareTriggerResolver: buttonId => _service.IsKeyboard
                        ? RazerKeyboardMacroTriggerResolver.Resolve(buttonId, RazerProductAliases.Canonical(_device.ProductId))
                        : RazerMouseMacroTriggerResolver.Resolve(RazerProductAliases.Canonical(_device.ProductId), buttonId, IsNaga),
                    canObserveHyperShiftLayer: false)
                {
                    DeviceInstanceId = _device.Id,
                };
                OnPropertyChanged(nameof(Mapping));
            }

            await _mapping.ReadAsync(cancellationToken).ConfigureAwait(true);
            // A read failure means the device advertised mapping but did not answer this
            // time; keep the card visible so the error is actionable instead of hiding it.
            MappingVisibility = _mapping.Rows.Count > 0 || _mapping.HasError
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException) MappingVisibility = Visibility.Collapsed;
            ErrorText = exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task PersistMappingProfileAsync(
        IReadOnlyList<ButtonMappingProfile> mappings,
        CancellationToken cancellationToken)
    {
        if (mappings.Count == 0)
        {
            return;
        }

        var mode = mappings[0].Mode ?? 0;
        var saved = await PersistMouseAsync(mouse =>
        {
            mouse.ButtonMappings = RazerHidMappingActions.MergeButtonMappings(
                mouse.ButtonMappings, mappings, mode);
        }, cancellationToken).ConfigureAwait(true);
        if (!saved)
        {
            throw new IOException("BLE mapping could not be saved to the profile.");
        }
    }

    [NotProfileScoped]
    public Task ApplyMappingAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(ApplyMappingCoreAsync, cancellationToken);

    private async Task ApplyMappingCoreAsync(CancellationToken cancellationToken)
    {
        if (_mapping is null) return;
        await _mapping.ApplyAsync(cancellationToken).ConfigureAwait(true);
        if (_mapping.HasError)
        {
            ErrorText = _mapping.ErrorText;
        }
        else
        {
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
    }

    public Task LoadDpiStagesAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadDpiStagesCoreAsync, cancellationToken);

    private async Task LoadDpiStagesCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            var service = _service;
            var document = _getProfile?.Invoke();
            var profileName = document?.ActiveProfileName;
            var profileId = await service.ResolveDpiProfileIdAsync(cancellationToken);
            var stages = await service.ReadDpiStagesAsync(profileId, cancellationToken);
            var dpi = await service.ReadDpiAsync(profileId, cancellationToken);
            if (!ReferenceEquals(service, _service) || service.DpiProfileId != profileId ||
                !ReferenceEquals(document, _getProfile?.Invoke()) || profileName != document?.ActiveProfileName)
                throw new OperationCanceledException();
            _dpiStagesOnboardProfileId = _confirmedMouseDpiProfileId = profileId;
            _confirmedMouseDpi = (dpi.X, dpi.Y);
            (DpiX, DpiY) = (dpi.X, dpi.Y);
            DpiRequiresRescan = false;
            ApplyDpiStages(stages);
            DpiStagesStatusText = string.Empty;
            DpiStagesVisibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException)
            {
                DpiStages.Clear();
                ActiveDpiStage = 1;
                DpiStagesVisibility = Visibility.Collapsed;
            }
            DpiStagesStatusText = exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    [ProfileSetting("ble.dpi-stages", DeviceCategory.Mouse)]
    public Task ApplyDpiStagesAsync(CancellationToken cancellationToken = default) =>
        ApplyDpiStagesAsync(CaptureMouseDpiStages(), _rememberedMouseDpiStages, cancellationToken);

    public Task LoadScrollAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadScrollCoreAsync, cancellationToken);

    private async Task LoadScrollCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            ApplyScroll(await _service.ReadScrollAsync(cancellationToken));
            ScrollStatusText = string.Empty;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException) ScrollVisibility = Visibility.Collapsed;
            ScrollStatusText = exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    private bool _scrollApplyFailed;
    [ProfileSetting("ble.scroll", DeviceCategory.Mouse)]
    public async Task ApplyScrollAsync(CancellationToken cancellationToken = default) =>
        _scrollApplyFailed = !await ApplyScrollCoreAsync(cancellationToken);

    private Task<bool> ApplyScrollCoreAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(
            (service, token) => service.SetScrollAsync(
                ScrollModeVisibility == Visibility.Visible ? (byte)SelectedScrollModeIndex : null,
                ScrollSmartReelVisibility == Visibility.Visible ? ScrollSmartReelEnabled : null,
                ScrollSmartReelThresholdVisibility == Visibility.Visible
                    ? (byte)Math.Round(ScrollSmartReelThreshold)
                    : null,
                ScrollAccelerationVisibility == Visibility.Visible
                    ? ScrollAccelerationEnabled
                    : null,
                token),
            state =>
            {
                ApplyScroll(state);
            },
            async (state, token) =>
            {
                var saved = await PersistMouseAsync(
                    mouse => ApplyScrollToProfile(mouse, state), token);
                ScrollStatusText = saved ? AppStrings.Text("BlackSharkSaved") : string.Empty;
                return saved;
            },
            token => _service!.ReadScrollAsync(token),
            (previous, token) => _service!.SetScrollAsync(
                previous.Mode,
                previous.SmartReel,
                previous.SmartReelThreshold,
                previous.Acceleration,
                token),
            cancellationToken);

    public Task LoadPowerAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadPowerCoreAsync, cancellationToken);

    private async Task LoadPowerCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            ApplyPower(await _service.ReadPowerAsync(cancellationToken));
            PowerStatusText = string.Empty;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException) PowerVisibility = Visibility.Collapsed;
            PowerStatusText = exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    [ProfileSetting("ble.power", DeviceCategory.Mouse)]
    public Task ApplyPowerAsync(CancellationToken cancellationToken = default) =>
        ApplyPowerAsync(CaptureMousePower(), cancellationToken);

    private Task<bool> ApplyPowerAsync(RazerBlePowerState draft, CancellationToken cancellationToken) =>
        RunWriteAsync(
            (service, token) => service.SetPowerAsync(
                draft.LowBatteryPercent, draft.AutoSleep, draft.SleepMinutes, draft.TimeToDim, token),
            state =>
            {
                ApplyPower(state);
            },
            async (state, token) =>
            {
                var saved = await PersistMouseAsync(
                    mouse => ApplyPowerToProfile(mouse, state), token);
                PowerStatusText = saved ? AppStrings.Text("BlackSharkSaved") : string.Empty;
                return saved;
            },
            token => _service!.ReadPowerAsync(token),
            (previous, token) => _service!.SetPowerAsync(
                previous.LowBatteryPercent,
                previous.AutoSleep,
                previous.SleepMinutes,
                previous.TimeToDim,
                token),
            cancellationToken);

    public Task LoadProfilesAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(LoadProfilesCoreAsync, cancellationToken);

    private async Task LoadProfilesCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || !BeginOperation()) return;
        try
        {
            var state = await _service.ReadProfilesAsync(cancellationToken);
            if (state.ActiveId is > 0 && state.Ids.Contains(state.ActiveId.Value))
                _service.MappingProfileId = state.ActiveId.Value;
            _profileIds = state.Ids;
            SelectedProfileIndex = state.ActiveId is { } active
                ? Math.Max(0, state.Ids.ToList().IndexOf(active))
                : 0;
            ProfilesVisibility = state.Ids.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProfileStatusText = state.ActiveId is { } id
                ? $"Active: Profile {id}"
                : string.Empty;
            OnPropertyChanged(nameof(ProfileOptions));
            OnPropertyChanged(nameof(SelectedProfileIndex));
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (exception is NotSupportedException)
            {
                _profileIds = [];
                ProfilesVisibility = Visibility.Collapsed;
            }
            ProfileStatusText = exception.Message;
            OnPropertyChanged(nameof(ProfileOptions));
            OnPropertyChanged(nameof(SelectedProfileIndex));
        }
        finally
        {
            EndOperation();
        }
    }

    [ProfileSetting("ble.onboard-profile", DeviceCategory.Mouse)]
    public Task ApplyProfileAsync(CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(ApplyProfileCoreAsync, cancellationToken);

    private async Task ApplyProfileCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null || _profileIds.Count == 0 || !BeginOperation()) return;
        var profileId = _profileIds[Math.Clamp(SelectedProfileIndex, 0, _profileIds.Count - 1)];
        RazerBleProfileState? previous = null;
        try
        {
            previous = await _service.ReadProfilesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            EndOperation();
            return;
        }
        catch
        {
            // The active profile is still writable; only the rollback target is lost.
        }

        var applied = false;
        try
        {
            await _service.SetActiveProfileAsync(profileId, cancellationToken);
            _service.MappingProfileId = profileId;
            ProfileStatusText = AppStrings.Text("BlackSharkSaved");
            if (!await PersistMouseAsync(mouse => mouse.ActiveOnboardProfileId = profileId, cancellationToken))
            {
                await RestorePreviousProfileAsync();
                ProfileStatusText = string.Empty;
                ErrorText = AppStrings.Text("ViperSettingAppliedProfileSaveFailed");
                return;
            }

            applied = true;
        }
        catch (OperationCanceledException)
        {
            await RestorePreviousProfileAsync();
            ProfileStatusText = string.Empty;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            await RestorePreviousProfileAsync();
            ProfileStatusText = string.Empty;
            ErrorText = exception.Message;
        }
        finally
        {
            EndOperation();
        }

        if (!applied) return;
        await LoadHapticStageAsync(cancellationToken);
        await LoadDpiStagesAsync(cancellationToken);
        await LoadScrollAsync(cancellationToken);
        await LoadPowerAsync(cancellationToken);
        await LoadLightingAsync(cancellationToken);
        await LoadMappingAsync(cancellationToken);

        async Task RestorePreviousProfileAsync()
        {
            if (previous?.ActiveId is not { } previousId) return;
            SelectedProfileIndex = Math.Max(0, _profileIds.ToList().IndexOf(previousId));
            try
            {
                await _service.SetActiveProfileAsync(previousId, CancellationToken.None);
                _service.MappingProfileId = previousId;
            }
            catch
            {
                // The save failure is the error the user must see.
            }
        }
    }

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidOperationException or ArgumentOutOfRangeException or
            NotSupportedException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or
            TimeoutException or OperationCanceledException;
}
