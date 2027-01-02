using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged
{
    private long _nextDpiRefresh;
    private bool _dpiRefreshing;
    private bool _pollingRecoveryRequired;

    [ProfileSetting("input.polling-rate", DeviceCategory.Unknown, powerScoped: true)]
    public Task ApplyPollingAsync(CancellationToken cancellationToken = default)
    {
        _service.LogSkippedControl(Connection.Definition.ProductId,
            $"apply polling rate requested: selected={SelectedPollingRate}, canWrite={CanWritePolling}, canEdit={CanEditPolling}, busy={IsPollingBusy}, options=[{string.Join(",", PollingOptions)}]");
        if (!CanWritePolling) return Task.CompletedTask;
        return RunWriteAsync(RazerHidBackendCapability.PollingRateWrite,
            () => IsPollingBusy, value => IsPollingBusy = value,
            async () =>
            {
                if (!PollingOptions.Contains(SelectedPollingRate)) throw new ArgumentOutOfRangeException(nameof(SelectedPollingRate));
                var requested = SelectedPollingRate;
                int? reported;
                try { reported = await _service.SetPollingRateAsync(Connection, requested, cancellationToken); }
                catch (InvalidOperationException error) when (IsKeyboard && error.InnerException is AggregateException)
                {
                    _pollingRecoveryRequired = true;
                    SelectedPollingRate = 0;
                    UpdateBasic(state => state with { PollingRate = null });
                    throw;
                }
                if (reported is not { } rate)
                {
                    // Missing readback is retryable, not evidence that polling-rate control is unsupported.
                    throw new RazerDeviceTimeoutException("Polling-rate write was acknowledged, but readback was unavailable.");
                }
                var previousRate = _basicState?.PollingRate ?? requested;
                SelectedPollingRate = rate;
                UpdateBasic(state => state with { PollingRate = rate });
                var previousProfile = ReadProfile(settings => IsKeyboard
                    ? settings.Keyboard.PollingRateHertz
                    : settings.Viper.PollingRateHertz);
                await SaveProfileAsync(
                    settings =>
                    {
                        if (IsKeyboard) settings.Keyboard.PollingRateHertz = rate;
                        else settings.Viper.PollingRateHertz = rate;
                    },
                    settings =>
                    {
                        if (IsKeyboard) settings.Keyboard.PollingRateHertz = previousProfile;
                        else settings.Viper.PollingRateHertz = previousProfile;
                    },
                    () =>
                    {
                        SelectedPollingRate = previousRate;
                        UpdateBasic(state => state with { PollingRate = previousRate });
                    },
                    async token => _ = await _service.SetPollingRateAsync(Connection, previousRate, token),
                    cancellationToken);
                // The firmware reports the stored rate back. A mismatch means the write did
                // not land, and saying "applied" alone would leave the owner guessing.
                if (rate != requested)
                {
                    _operationStatusOverride = AppStrings.FormatText("RazerHidPollingRateMismatch", requested, rate);
                    OnPropertyChanged(nameof(OperationStatusText));
                }
            }, cancellationToken);
    }

    [ProfileSetting("mouse.dpi", DeviceCategory.Mouse, powerScoped: true)]
    public async Task ApplyDpiAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditDpi) return;
        if (_confirmedMouseDpiStages is { Stages.Count: 1 } single && CanWriteDpiStages)
        {
            ReplaceDpiStages(new(1, [single.Stages[0] with { X = DpiX, Y = DpiY }]), confirm: false);
            await ApplyDpiStagesAsync(cancellationToken);
            return;
        }

        var (x, y) = (DpiX, Connection.Definition.SupportsIndependentDpi ? DpiY : DpiX);
        var previous = _currentDpi;
        var profile = _getActiveProfile?.Invoke();
        var dpiKey = profile is null ? null : Connection.DpiFallbackKey(profile);
        var slot = ActiveOnboardProfileId;
        var generation = _service.GetCalibrationConnectionGeneration(Connection);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _dpiLifetime.Token);
        await RunWriteAsync(RazerHidBackendCapability.DpiWrite,
            () => IsDpiBusy, value => IsDpiBusy = value,
            () => _service.RunExclusiveAsync(Connection, async token =>
            {
                var profileId = await ResolveDpiEditSlotAsync(slot, profile, token);
                var saved = ReadProfile(settings => (settings.Viper.DpiX, settings.Viper.DpiY,
                    Sync: settings.Viper.DpiStages?.SynchronizeActiveDpi), profile, dpiKey);
                if (!SameDpiLink(generation)) throw new RazerReportMismatchException("DPI connection changed.");
                var reported = await _service.SetDpiAsync(Connection, x, y, token, profileId);
                token.ThrowIfCancellationRequested();
                if (!SameDpiLink(generation) || !await IsOnboardEditCurrentAsync(profileId, token))
                    throw new RazerReportMismatchException("DPI edit target changed.");
                if (reported is { } actual && actual != (x, y))
                {
                    SetCurrentDpi(new(actual.X, actual.Y, DpiSource.Device));
                    _operationStatusOverride = AppStrings.FormatText("RazerHidDpiMismatch", actual.X, actual.Y, x, y);
                    return;
                }
                await SaveProfileAsync(
                    settings =>
                    {
                        settings.Viper.DpiX = x;
                        settings.Viper.DpiY = y;
                        if (settings.Viper.DpiStages is { } table) table.SynchronizeActiveDpi = false;
                    },
                    settings =>
                    {
                        settings.Viper.DpiX = saved.DpiX;
                        settings.Viper.DpiY = saved.DpiY;
                        if (saved.Sync is { } sync && settings.Viper.DpiStages is { } table) table.SynchronizeActiveDpi = sync;
                    },
                    null,
                    async _ =>
                    {
                        try
                        {
                            if (!SameDpiLink(generation) || !await IsOnboardEditCurrentAsync(profileId, _dpiLifetime.Token) ||
                                !SameDpiLink(generation)) throw new RazerReportMismatchException("DPI rollback target changed.");
                            if (previous is not { } old) throw new RazerReportMismatchException("Previous DPI unavailable.");
                            var restored = await _service.SetDpiAsync(Connection, old.X, old.Y, _dpiLifetime.Token, profileId);
                            if (restored is { } value && value != (old.X, old.Y))
                                throw new RazerReportMismatchException("DPI rollback did not match.");
                        }
                        catch (Exception error) when (IsTransportFailure(error)) { MarkRequiresRescan(); throw; }
                    }, token, profile, dpiKey);
                if (SameDpiLink(generation)) SetCurrentDpi(new(x, y, reported is null ? DpiSource.Acknowledged : DpiSource.Device));
            }, lifetime.Token), lifetime.Token);
        if (!_operationSucceeded && !_dpiRecoveryRequired && !RequiresRescan && SameDpiLink(generation) && slot == ActiveOnboardProfileId)
            SetCurrentDpi(previous);
        LogDpiEdit(slot, (x, y), null, true, generation);
    }

    private async Task<byte> ResolveDpiEditSlotAsync(byte slot, ProfileDefinition? profile, CancellationToken token)
    {
        var actual = await _service.ResolveActiveProfileIdAsync(Connection, allowFallback: false, cancellationToken: token);
        token.ThrowIfCancellationRequested();
        if ((slot != 0 && actual != slot) || slot != ActiveOnboardProfileId || !ReferenceEquals(profile, _getActiveProfile?.Invoke()))
            throw new RazerReportMismatchException("DPI edit target changed.");
        return actual;
    }

    public async Task LoadDpiStagesAsync(CancellationToken cancellationToken = default, Func<bool>? visible = null)
    {
        if ((!_dpiRecoveryRequired && !Has(RazerHidBackendCapability.DpiStagesRead)) || RequiresRescan || _disposed != 0 || IsDpiStagesLoading ||
            IsDpiStagesBusy || IsDpiBusy || _service.IsCalibrationLinkDown(Connection) ||
            (!_dpiRecoveryRequired && HasDpiDraft()) || visible?.Invoke() == false) return;
        IsDpiStagesLoading = true;
        try
        {
            if (_dpiRecoveryRequired)
            {
                await _service.RunExclusiveAsync(Connection, token => RecoverDpiCoreAsync(token, visible), cancellationToken);
                return;
            }
            var slot = ActiveOnboardProfileId;
            var generation = _service.GetCalibrationConnectionGeneration(Connection);
            var state = await _service.RunExclusiveAsync(Connection,
                token => _service.GetDpiStagesAsync(Connection, token), cancellationToken);
            if (!SameDpiLink(generation) || cancellationToken.IsCancellationRequested || slot != ActiveOnboardProfileId || HasDpiDraft()) return;
            AcceptDpiStages(state);
            _nextDpiRefresh = Environment.TickCount64 + 700;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            LogDpiState(exception.Message);
            if (_dpiRecoveryRequired)
            {
                _nextDpiRefresh = Environment.TickCount64 + 10_000;
                HandleFailure(exception);
            }
            else HandleOptionalFailure(exception, RazerHidBackendCapability.DpiStagesRead);
        }
        finally
        {
            IsDpiStagesLoading = false;
        }
    }

    private async Task RecoverDpiCoreAsync(CancellationToken token, Func<bool>? visible)
    {
        var generation = _service.GetCalibrationConnectionGeneration(Connection);
        var slot = ActiveOnboardProfileId;
        var profileId = await _service.ResolveActiveProfileIdAsync(Connection, false, token);
        if (slot != 0 && slot != profileId) return;
        var table = Has(RazerHidBackendCapability.DpiStagesRead)
            ? await _service.GetDpiStagesAsync(Connection, token, profileId: profileId) : null;
        var live = Has(RazerHidBackendCapability.DpiRead)
            ? await _service.GetDpiAsync(Connection, token, profileId) : ((int X, int Y)?)null;
        if (table is null && live is null) return;
        var currentProfileId = await _service.ResolveActiveProfileIdAsync(Connection, false, token);
        token.ThrowIfCancellationRequested();
        if (!SameDpiLink(generation) || slot != ActiveOnboardProfileId || profileId != currentProfileId || visible?.Invoke() == false) return;
        _dpiRecoveryRequired = false;
        _freshDeviceDpi = live.HasValue;
        if (live is { } value) SetCurrentDpi(new(value.X, value.Y, DpiSource.Device));
        if (table is not null) AcceptDpiStages(table);
        ErrorText = string.Empty;
        _nextDpiRefresh = Environment.TickCount64 + 700;
        NotifyDpiStageModeChanged();
    }

    private bool HasDpiDraft()
    {
        if (_currentDpi is { } dpi ? (DpiX, DpiY) != (dpi.X, dpi.Y) : DpiX != 0 || DpiY != 0) return true;
        if (_confirmedMouseDpiStages is not { } confirmed) return false;
        if (DpiStages.Count != confirmed.Stages.Count || ActiveDpiStage != confirmed.ActiveStage) return true;
        for (var i = 0; i < DpiStages.Count; i++)
            if ((DpiStages[i].X, DpiStages[i].Y) != (confirmed.Stages[i].X, confirmed.Stages[i].Y)) return true;
        return false;
    }

    // Poll only on the visible DPI page. A private key is a hint, never a substitute for reading the active number.
    public async Task RefreshDpiStageAsync(CancellationToken cancellationToken = default,
        bool force = false, Func<bool>? visible = null)
    {
        if (_dpiRefreshing || (!force && Environment.TickCount64 < _nextDpiRefresh) ||
            (!_dpiRecoveryRequired && !Has(RazerHidBackendCapability.DpiStagesRead)) || !CanRefresh()) return;
        if (_dpiRecoveryRequired) { await LoadDpiStagesAsync(cancellationToken, visible); return; }
        var previous = _confirmedMouseDpiStages;
        var slot = ActiveOnboardProfileId;
        var profile = _getActiveProfile?.Invoke();
        var generation = _service.GetCalibrationConnectionGeneration(Connection);
        _dpiRefreshing = true;
        _nextDpiRefresh = Environment.TickCount64 + 700;
        try
        {
            await _service.TryReadDpiAsync(Connection, async token =>
            {
                if (!Current()) return;
                var state = await _service.GetDpiStagesAsync(Connection, token, log: false);
                if (!Current()) return;
                if (state.ActiveStage == previous?.ActiveStage && state.Stages.SequenceEqual(previous.Stages))
                {
                    if (AcknowledgedDpi is { } ack && ack != (DpiX, DpiY))
                    {
                        SetCurrentDpi(new(ack.X, ack.Y, DpiSource.Acknowledged));
                        LogDpiState();
                    }
                    return;
                }
                _freshDeviceDpi = false;
                if (Has(RazerHidBackendCapability.DpiRead))
                {
                    try
                    {
                        var actual = await _service.GetDpiAsync(Connection, token, log: false);
                        if (!Current()) return;
                        SetCurrentDpi(new(actual.X, actual.Y, DpiSource.Device));
                        _freshDeviceDpi = true;
                    }
                    catch (RazerCommandUnsupportedException) { Connection.ExcludeUnsupportedRead(RazerHidBackendCapability.DpiRead); }
                    catch (Exception e) when (e is InvalidDataException or RazerDeviceTimeoutException { WirelessLinkDown: false }) { }
                }
                if (Current()) AcceptDpiStages(state);
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or
            NotSupportedException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            _nextDpiRefresh = Environment.TickCount64 + 10_000;
            LogDpiState(e.Message);
            if (e is RazerCommandUnsupportedException) HandleOptionalFailure(e, RazerHidBackendCapability.DpiStagesRead);
        }
        finally { _dpiRefreshing = false; }

        bool CanRefresh() => DpiIdle && IsReady && !IsBasicBusy && _mapping?.IsBusy != true &&
            !_service.IsCalibrationLinkDown(Connection) && !cancellationToken.IsCancellationRequested &&
            (_dpiRecoveryRequired || !HasDpiDraft()) && (visible?.Invoke() ?? true);
        bool Current() => CanRefresh() && SameDpiLink(generation) && slot == ActiveOnboardProfileId &&
            ReferenceEquals(previous, _confirmedMouseDpiStages) && ReferenceEquals(profile, _getActiveProfile?.Invoke());
    }

    /// <summary>Applies one stage immediately, the way the hardware DPI button does.</summary>
    internal async Task SwitchDpiStageAsync(byte stage, CancellationToken cancellationToken = default)
    {
        if (!CanSwitchDpiStage || stage < 1 || stage > DpiStages.Count) return;
        ActiveDpiStage = stage;
        if (PrepareDpiStagesAutoApply(cancellationToken) is { } apply) await apply();
    }

    [ProfileSetting("mouse.dpi-stages", DeviceCategory.Mouse, powerScoped: true)]
    public async Task ApplyDpiStagesAsync(CancellationToken cancellationToken = default)
    {
        if (!CanWriteDpiStages || !CanEditDpiStages || _confirmedMouseDpiStages is not { } previous) return;
        var sync = CanWriteDpi;
        if (!sync && (ActiveDpiStage != previous.ActiveStage || DpiStages.Count != previous.Stages.Count))
        {
            ReplaceDpiStages(previous);
            return;
        }
        var profile = _getActiveProfile?.Invoke();
        var dpiKey = profile is null ? null : Connection.DpiFallbackKey(profile);
        var slot = ActiveOnboardProfileId;
        var previousDpi = _currentDpi;
        var generation = _service.GetCalibrationConnectionGeneration(Connection);
        var state = RazerDpiTable.Capture(this);
        var remembered = state.Stages.Count > 1 ? state : _rememberedMouseDpiStages;
        var active = state.Active;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _dpiLifetime.Token);
        await RunWriteAsync(RazerHidBackendCapability.DpiStagesWrite,
            () => IsDpiStagesBusy, value => IsDpiStagesBusy = value,
            () => _service.RunExclusiveAsync(Connection, async token =>
            {
                var profileId = await ResolveDpiEditSlotAsync(slot, profile, token);
                var saved = ReadProfile(settings => (settings.Viper.DpiStages, settings.Viper.DpiX, settings.Viper.DpiY), profile, dpiKey);
                var writer = new HidDpiWriter(_service, Connection, profileId, () => SameDpiLink(generation), IsOnboardEditCurrentAsync);
                try
                {
                    var dpi = await WriteDpiStagesAndDpiAsync(writer, state, sync ? (active.X, active.Y) : null, token);
                    await writer.CheckTargetAsync(token);
                    await SaveProfileAsync(
                        settings =>
                        {
                            if (!sync && settings.Viper.DpiStages is { SynchronizeActiveDpi: true })
                                settings.Viper.DpiX = settings.Viper.DpiY = null;
                            settings.Viper.DpiStages = RazerDpiTable.ToProfile(state, remembered, sync);
                            if (sync) (settings.Viper.DpiX, settings.Viper.DpiY) = (active.X, active.Y);
                        },
                        settings => (settings.Viper.DpiStages, settings.Viper.DpiX, settings.Viper.DpiY) = saved,
                        null, RestoreAsync, token, profile, dpiKey);
                    if (!SameDpiLink(generation)) return;
                    ReplaceDpiStages(state);
                    _rememberedMouseDpiStages = remembered;
                    if (dpi is not null) SetCurrentDpi(dpi);
                    else if (_currentDpi?.Source == DpiSource.Stage) SetCurrentDpi(new(active.X, active.Y, DpiSource.Stage));
                }
                catch (Exception exception) when (exception is not RazerHidSettingProfileSaveException)
                {
                    try { await RestoreAsync(CancellationToken.None); }
                    catch (Exception rollbackException)
                    {
                        throw new AggregateException("DPI stages could not be restored after a failed update.",
                            exception, rollbackException);
                    }
                    throw;
                }

                async Task RestoreAsync(CancellationToken _)
                {
                    if (!SameDpiLink(generation) || slot != ActiveOnboardProfileId) return;
                    try
                    {
                        await WriteDpiStagesAndDpiAsync(writer, previous,
                            sync && previousDpi is { } old ? (old.X, old.Y) : null, _dpiLifetime.Token);
                    }
                    catch (Exception error) when (IsTransportFailure(error)) { MarkRequiresRescan(); throw; }
                }
            }, lifetime.Token), lifetime.Token);
        if (!_operationSucceeded && SameDpiLink(generation) && _confirmedMouseDpiStages == previous)
        {
            ReplaceDpiStages(previous);
            SetCurrentDpi(previousDpi);
        }
        LogDpiEdit(slot, (active.X, active.Y), state, sync, generation);
    }

    private void InvalidateDpiAfterRollback()
    {
        Connection.ForgetDpi();
        _dpiRecoveryRequired = true;
        _confirmedMouseDpiStages = null;
        _freshDeviceDpi = false;
        _nextDpiRefresh = 0;
        DpiStages.Clear();
        SetCurrentDpi(null);
        OnCapabilityChanged();
    }

    [ProfileSetting("mouse.idle-timeout", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyIdleTimeoutAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.IdleTimeoutWrite,
            () => IsIdleBusy, value => IsIdleBusy = value,
            async () =>
            {
                var previous = _basicState?.IdleTimeoutSeconds ?? IdleTimeoutSeconds;
                var previousProfile = ReadProfile(settings => settings.Viper.IdleSeconds);
                await _service.SetIdleTimeoutAsync(Connection, IdleTimeoutSeconds, cancellationToken);
                if (Has(RazerHidBackendCapability.IdleTimeoutRead))
                    IdleTimeoutSeconds = await _service.GetIdleTimeoutAsync(Connection, cancellationToken);
                UpdateBasic(state => state with { IdleTimeoutSeconds = IdleTimeoutSeconds });
                await SaveProfileAsync(
                    settings => settings.Viper.IdleSeconds = IdleTimeoutSeconds,
                    settings => settings.Viper.IdleSeconds = previousProfile,
                    () =>
                    {
                        IdleTimeoutSeconds = previous;
                        UpdateBasic(state => state with { IdleTimeoutSeconds = previous });
                    },
                    token => _service.SetIdleTimeoutAsync(Connection, previous, token),
                    cancellationToken);
            }, cancellationToken);

    [ProfileSetting("mouse.low-battery", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyLowBatteryThresholdAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.LowBatteryThresholdWrite,
            () => IsLowBatteryBusy, value => IsLowBatteryBusy = value,
            async () =>
            {
                var previous = _basicState?.LowBatteryThresholdPercent ?? LowBatteryThresholdPercent;
                var previousProfile = ReadProfile(settings => settings.Viper.LowBatteryThresholdPercent);
                await _service.SetLowBatteryThresholdAsync(Connection, LowBatteryThresholdPercent, cancellationToken);
                if (Has(RazerHidBackendCapability.LowBatteryThresholdRead))
                    LowBatteryThresholdPercent = await _service.GetLowBatteryThresholdAsync(Connection, cancellationToken);
                UpdateBasic(state => state with { LowBatteryThresholdPercent = LowBatteryThresholdPercent });
                await SaveProfileAsync(
                    settings => settings.Viper.LowBatteryThresholdPercent = LowBatteryThresholdPercent,
                    settings => settings.Viper.LowBatteryThresholdPercent = previousProfile,
                    () =>
                    {
                        LowBatteryThresholdPercent = previous;
                        UpdateBasic(state => state with { LowBatteryThresholdPercent = previous });
                    },
                    token => _service.SetLowBatteryThresholdAsync(Connection, previous, token),
                    cancellationToken);
            }, cancellationToken);

    [ProfileSetting("mouse.auto-sleep", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyAutoSleepAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.AutoSleepWrite,
            () => IsAutoSleepBusy, value => IsAutoSleepBusy = value,
            async () =>
            {
                var previous = _basicState?.AutoSleepEnabled ?? AutoSleepEnabled;
                var previousProfile = ReadProfile(settings => settings.Viper.AutoSleepSeconds);
                await _service.SetAutoSleepAsync(Connection, AutoSleepEnabled, cancellationToken);
                if (Has(RazerHidBackendCapability.AutoSleepRead))
                    AutoSleepEnabled = await _service.GetAutoSleepAsync(Connection, cancellationToken);
                UpdateBasic(state => state with { AutoSleepEnabled = AutoSleepEnabled });
                await SaveProfileAsync(
                    settings => settings.Viper.AutoSleepSeconds = AutoSleepEnabled ? 1 : 0,
                    settings => settings.Viper.AutoSleepSeconds = previousProfile,
                    () =>
                    {
                        AutoSleepEnabled = previous;
                        UpdateBasic(state => state with { AutoSleepEnabled = previous });
                    },
                    token => _service.SetAutoSleepAsync(Connection, previous, token),
                    cancellationToken);
            }, cancellationToken);

    [ProfileSetting("mouse.charge-limit", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyChargeLimiterAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.BatteryChargeLimiterWrite,
            () => IsChargeLimiterBusy, value => IsChargeLimiterBusy = value,
            async () =>
            {
                var previousEnabled = _basicState?.BatteryChargeLimiterEnabled ?? ChargeLimiterEnabled;
                var previousPercent = _basicState?.BatteryChargeLimiterPercent ?? ChargeLimiterPercent;
                var previousProfile = ReadProfile(settings => settings.Viper.ChargeLimitPercent);
                await _service.SetBatteryChargeLimiterAsync(
                    Connection, checked((byte)ChargeLimiterPercent), ChargeLimiterEnabled, cancellationToken);
                if (Has(RazerHidBackendCapability.BatteryChargeLimiterRead))
                {
                    var (level, enabled) = await _service.GetBatteryChargeLimiterAsync(Connection, cancellationToken);
                    ChargeLimiterPercent = level;
                    ChargeLimiterEnabled = enabled;
                }
                UpdateBasic(state => state with
                {
                    BatteryChargeLimiterEnabled = ChargeLimiterEnabled,
                    BatteryChargeLimiterPercent = ChargeLimiterPercent,
                });
                await SaveProfileAsync(
                    settings => settings.Viper.ChargeLimitPercent =
                        ChargeLimiterEnabled ? ChargeLimiterPercent : 0,
                    settings => settings.Viper.ChargeLimitPercent = previousProfile,
                    () =>
                    {
                        ChargeLimiterEnabled = previousEnabled;
                        ChargeLimiterPercent = previousPercent;
                        UpdateBasic(state => state with
                        {
                            BatteryChargeLimiterEnabled = previousEnabled,
                            BatteryChargeLimiterPercent = previousPercent,
                        });
                    },
                    token => _service.SetBatteryChargeLimiterAsync(
                        Connection,
                        checked((byte)previousPercent),
                        previousEnabled,
                        token),
                    cancellationToken);
            }, cancellationToken);

}
