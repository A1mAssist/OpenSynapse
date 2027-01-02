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
        if (!CanWriteDpi) return Task.FromResult(false);
        if (_confirmedMouseDpiStages is { Stages.Count: 1 } single)
            return ApplyDpiStagesAsync(new(1, [single.Stages[0] with { X = draft.X, Y = draft.Y }]),
                _rememberedMouseDpiStages, cancellationToken);
        return _lifetime.RunAsync(token => WriteDpiAsync(null, null, draft, token), cancellationToken);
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
                var connection = service.DpiConnection;
                var brightness = await service.SetBrightnessAsync(Brightness, token);
                using var operation = EnterWriteOperation(service, connection);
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
                var service = _service;
                var connection = service?.DpiConnection;
                var saved = await PersistLightingAsync(BuildLightingProfile(), token);
                if (IsWriteCurrent(service, connection))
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
        try { await ReadDpiStateAsync(_service, false, cancellationToken); }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _service.LogDpi($"source=load slot={_service.DpiProfileId} failed={exception.Message}");
            DpiStagesStatusText = exception.Message;
            _retryDpiRead = true;
            _nextDpiRefresh = Environment.TickCount64 + 3000;
        }
        finally { EndOperation(); }
    }

    private long _nextDpiRefresh;
    private bool _refreshingDpi;
    private bool _retryDpiRead;

    internal Task RefreshDpiStagesIfDueAsync(CancellationToken token, bool force = false, Func<bool>? visible = null) =>
        _lifetime.RunAsync(async ct =>
        {
            if (_refreshingDpi || IsBusy || IsDisposed || IsFirmwareMaintained || IsLayla ||
                _service is not { IsKeyboard: false } service) return;
            if (service.DpiConnection is not { } connection)
            {
                if (_dpiConnection is null) return;
                _dpiConnection = null;
                _nextDpiRefresh = 0;
                NotifyDpiStageModeChanged();
                return;
            }
            if (HasDpiDraft() ||
                _confirmedMouseDpiStages is null && !_retryDpiRead && SameDpiTarget ||
                !force && Environment.TickCount64 < _nextDpiRefresh || visible?.Invoke() == false ||
                ProfileOperationGate?.Wait(0) == false) return;
            _refreshingDpi = true;
            try { await ReadDpiStateAsync(service, true, ct, visible); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IsExpectedException(error))
            {
                service.LogDpi($"source=hardware slot={service.DpiProfileId} failed={error.Message}");
                _nextDpiRefresh = Environment.TickCount64 + 10000;
            }
            finally
            {
                _refreshingDpi = false;
                ProfileOperationGate?.Release();
            }
        }, token);

    private bool HasDpiDraft() => SameDpiTarget && (
        _confirmedMouseDpi is { } dpi && (DpiX != dpi.X || DpiY != dpi.Y) ||
        _confirmedMouseDpiStages is { } table && (ActiveDpiStage != table.ActiveStage ||
            DpiStages.Count != table.Stages.Count || DpiStages.Where((row, i) =>
                row.X != table.Stages[i].X || row.Y != table.Stages[i].Y).Any()));

    private void ConfirmDpi((int X, int Y)? value, byte profileId, long? connection)
    {
        _dpiConnection = connection;
        _confirmedMouseDpiProfileId = profileId;
        _confirmedMouseDpi = value;
        _dpiStagesProfileDocument = _getProfile?.Invoke();
        _dpiStagesProfileName = _dpiStagesProfileDocument?.ActiveProfileName;
        (DpiX, DpiY) = value is { } dpi ? (dpi.X, dpi.Y) : (double.NaN, double.NaN);
    }

    private async Task ReadDpiStateAsync(RazerBleDeviceService service, bool poll, CancellationToken token,
        Func<bool>? visible = null)
    {
        if (service.DpiConnection is not { } connection) return;
        var document = _getProfile?.Invoke();
        var profile = document?.ActiveProfileName;
        var profileId = await service.ResolveDpiProfileIdAsync(token);
        RazerBleDpiStages? table = null;
        var tableFailed = false;
        string? error = null;
        try { table = await service.ReadDpiStagesAsync(profileId, token); }
        catch (NotSupportedException ex) { error = ex.Message; }
        catch (InvalidOperationException ex) when (service.DpiConnection == connection && !token.IsCancellationRequested)
        {
            // A rejected or malformed 0B:84 does not invalidate the independent 0B:81 reading.
            tableFailed = true;
            error = ex.Message;
        }
        var sameTarget = SameDpiTarget && profileId == _confirmedMouseDpiProfileId;
        var sameTable = sameTarget && table is not null && _confirmedMouseDpiStages is { } previous &&
            previous.Stages.SequenceEqual(table.Stages);
        var changed = !sameTarget || table?.ActiveStage != _confirmedMouseDpiStages?.ActiveStage || table is not null && !sameTable;
        _nextDpiRefresh = Environment.TickCount64 + 800;
        if (poll && !changed && !_retryDpiRead && !tableFailed && !DpiRequiresRescan) return;
        (int X, int Y)? live = null;
        try { live = await service.ReadLiveDpiAsync(profileId, token); }
        catch (Exception ex) when (ex is not OperationCanceledException && IsExpectedException(ex))
        {
            error ??= ex.Message;
        }
        if (token.IsCancellationRequested || !ReferenceEquals(service, _service) || service.DpiConnection != connection ||
            service.DpiProfileId != profileId || !ReferenceEquals(document, _getProfile?.Invoke()) ||
            profile != document?.ActiveProfileName || poll && (IsBusy || HasDpiDraft() || visible?.Invoke() == false)) return;
        var sent = table is null || DpiRequiresRescan ? null : service.SentDpi(profileId, table);
        var actual = live ?? sent ?? (!changed && !DpiRequiresRescan ? _confirmedMouseDpi : null);
        var via = live.HasValue ? "read" : sent.HasValue ? "sent" : actual.HasValue ? "cached" : "stage";
        if (actual is null && table is not null && (!DpiRequiresRescan || service.DpiReadUnsupported))
        {
            var active = table.Stages[table.ActiveStage - 1];
            actual = (active.X, active.Y);
        }
        _retryDpiRead = tableFailed || live is null && !service.DpiReadUnsupported;
        if (tableFailed)
        {
            service.LogDpi($"source={(poll ? "hardware" : "load")} slot={profileId} failed={error}");
            _nextDpiRefresh = Environment.TickCount64 + (poll ? 10000 : 3000);
        }
        else if (_retryDpiRead) _nextDpiRefresh += 3000;
        _syncingDpi = true;
        try
        {
            if (actual is { } value)
            {
                if ((changed && !tableFailed) || _confirmedMouseDpi != value)
                    service.LogDpi($"source={(poll ? "hardware" : "load")} slot={profileId} active={table?.ActiveStage} " +
                        $"stages={table?.Stages.Count} x={value.X} y={value.Y} via={via}");
                ConfirmDpi(value, profileId, connection);
            }
            else if (!sameTarget) ConfirmDpi(null, profileId, connection);
            if (tableFailed && sameTarget)
                _dpiStagesOnboardProfileId = null; // Keep the last table visible but not writable until revalidated.
            else if (table is null)
            {
                _confirmedMouseDpiStages = _rememberedMouseDpiStages = null;
                _dpiStagesOnboardProfileId = null;
                DpiStages.Clear();
                ActiveDpiStage = 1;
                DpiStagesVisibility = Visibility.Collapsed;
            }
            else
            {
                _dpiStagesOnboardProfileId = profileId;
                if (poll && sameTable && DpiStages.Count == table.Stages.Count)
                {
                    _confirmedMouseDpiStages = table;
                    if (table.Stages.Count > 1) _rememberedMouseDpiStages = table;
                    ActiveDpiStage = table.ActiveStage;
                }
                else ApplyDpiStages(table);
                DpiStagesVisibility = Visibility.Visible;
            }
            if (DpiRequiresRescan && ErrorText == DpiStagesStatusText) ErrorText = error ?? string.Empty;
            if (!tableFailed && actual.HasValue) DpiRequiresRescan = false;
            DpiStagesStatusText = error ?? string.Empty;
        }
        finally { _syncingDpi = false; NotifyDpiStageModeChanged(); }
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
                var service = _service;
                var connection = service?.DpiConnection;
                var saved = await PersistMouseAsync(
                    mouse => ApplyScrollToProfile(mouse, state), token);
                if (IsWriteCurrent(service, connection))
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
                var service = _service;
                var connection = service?.DpiConnection;
                var saved = await PersistMouseAsync(
                    mouse => ApplyPowerToProfile(mouse, state), token);
                if (IsWriteCurrent(service, connection))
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
        if (_service is not { } service || service.DpiConnection is not { } connection ||
            _profileIds.Count == 0 || !BeginOperation()) return;
        var profileId = _profileIds[Math.Clamp(SelectedProfileIndex, 0, _profileIds.Count - 1)];
        RazerBleProfileState? previous = null;
        var applied = false;
        try
        {
            using var operation = EnterWriteOperation(service, connection);
            try { previous = await service.ReadProfilesAsync(cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch { /* The active profile is writable; only the rollback target is lost. */ }
            if (!IsCurrent()) return;
            await service.SetActiveProfileAsync(profileId, cancellationToken);
            if (!IsCurrent()) return;
            service.MappingProfileId = profileId;
            if (!await PersistMouseAsync(mouse => mouse.ActiveOnboardProfileId = profileId, cancellationToken))
            {
                await RestorePreviousProfileAsync();
                if (!IsCurrent()) return;
                ProfileStatusText = string.Empty;
                ErrorText = AppStrings.Text("ViperSettingAppliedProfileSaveFailed");
                return;
            }
            if (!IsCurrent()) return;
            ProfileStatusText = AppStrings.Text("BlackSharkSaved");
            applied = true;
        }
        catch (OperationCanceledException)
        {
            await RestorePreviousProfileAsync();
            if (IsCurrent()) ProfileStatusText = string.Empty;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            await RestorePreviousProfileAsync();
            if (!IsCurrent()) return;
            ProfileStatusText = string.Empty;
            ErrorText = exception.Message;
        }
        finally { EndOperation(); }

        if (!applied) return;
        try
        {
            foreach (var load in new Func<CancellationToken, Task>[] { LoadHapticStageAsync, LoadDpiStagesAsync,
                LoadScrollAsync, LoadPowerAsync, LoadLightingAsync, LoadMappingAsync })
            {
                if (!IsCurrent()) return;
                using var operation = EnterWriteOperation(service, connection);
                await load(cancellationToken);
            }
        }
        catch (OperationCanceledException) { }

        bool IsCurrent() => IsWriteCurrent(service, connection);

        async Task RestorePreviousProfileAsync()
        {
            if (!IsCurrent() || previous?.ActiveId is not { } previousId) return;
            try
            {
                using var operation = EnterWriteOperation(service, connection);
                await service.SetActiveProfileAsync(previousId, CancellationToken.None);
                if (!IsCurrent()) return;
                service.MappingProfileId = previousId;
                SelectedProfileIndex = Math.Max(0, _profileIds.ToList().IndexOf(previousId));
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
            TimeoutException or OperationCanceledException or System.Runtime.InteropServices.COMException;
}
