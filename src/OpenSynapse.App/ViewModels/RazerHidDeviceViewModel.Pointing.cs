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
    private static readonly TimeSpan DpiStageRefreshInterval = TimeSpan.FromSeconds(10);
    private DateTimeOffset _lastDpiStageRefresh;

    [ProfileSetting("input.polling-rate", DeviceCategory.Unknown, powerScoped: true)]
    public Task ApplyPollingAsync(CancellationToken cancellationToken = default)
    {
        _service.LogSkippedControl(Connection.Definition.ProductId,
            $"apply polling rate requested: selected={SelectedPollingRate}, canWrite={CanWritePolling}, canEdit={CanEditPolling}, busy={IsPollingBusy}, options=[{string.Join(",", PollingOptions)}]");
        return RunWriteAsync(RazerHidBackendCapability.PollingRateWrite,
            () => IsPollingBusy, value => IsPollingBusy = value,
            async () =>
            {
                if (!PollingOptions.Contains(SelectedPollingRate)) throw new ArgumentOutOfRangeException(nameof(SelectedPollingRate));
                var requested = SelectedPollingRate;
                var reported = await _service.SetPollingRateAsync(Connection, requested, cancellationToken);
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
    public Task ApplyDpiAsync(CancellationToken cancellationToken = default)
    {
        if (_confirmedMouseDpiStages is { Stages.Count: 1 } single && CanWriteDpiStages)
        {
            // Keep disabled stages in sync so a profile replay cannot restore the old sensitivity.
            ReplaceDpiStages(new(1, [single.Stages[0] with { X = DpiX, Y = DpiY }]), confirm: false);
            return ApplyDpiStagesAsync(cancellationToken);
        }
        return RunWriteAsync(RazerHidBackendCapability.DpiWrite,
            () => IsDpiBusy, value => IsDpiBusy = value,
            () => _service.RunExclusiveAsync(Connection, async operationToken =>
            {
                var profileId = await _service.ResolveActiveProfileIdAsync(
                    Connection, allowFallback: false, cancellationToken: operationToken);
                var requestedX = DpiX;
                var requestedY = DpiY;
                var previousX = _basicState?.DpiX ?? requestedX;
                var previousY = _basicState?.DpiY ?? requestedY;
                var previousProfile = ReadProfile(settings => (settings.Viper.DpiX, settings.Viper.DpiY));
                var reported = await _service.SetDpiAsync(Connection, DpiX, DpiY, operationToken, profileId);
                if (reported is not { } dpi)
                {
                    // The device could not be read back, so the state keeps the values it
                    // had. Claiming the requested DPI would state something unknown.
                    throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
                }
                (DpiX, DpiY) = (dpi.X, dpi.Y);
                UpdateBasic(state => state with { DpiX = dpi.X, DpiY = dpi.Y });
                await SaveProfileAsync(
                    settings =>
                    {
                        settings.Viper.DpiX = dpi.X;
                        settings.Viper.DpiY = dpi.Y;
                    },
                    settings =>
                    {
                        settings.Viper.DpiX = previousProfile.DpiX;
                        settings.Viper.DpiY = previousProfile.DpiY;
                    },
                    () =>
                    {
                        (DpiX, DpiY) = (previousX, previousY);
                        UpdateBasic(state => state with { DpiX = previousX, DpiY = previousY });
                    },
                    async token => _ = await _service.SetDpiAsync(Connection, previousX, previousY, token, profileId),
                    operationToken);
                if (dpi.X != requestedX || dpi.Y != requestedY)
                {
                    _operationStatusOverride = AppStrings.FormatText("RazerHidDpiMismatch", requestedX, requestedY, dpi.X, dpi.Y);
                    OnPropertyChanged(nameof(OperationStatusText));
                }
            }, cancellationToken), cancellationToken);
    }

    public async Task LoadDpiStagesAsync(CancellationToken cancellationToken = default)
    {
        if (!Has(RazerHidBackendCapability.DpiStagesRead) || RequiresRescan || IsDpiStagesLoading) return;
        IsDpiStagesLoading = true;
        try
        {
            ReplaceDpiStages(await _service.GetDpiStagesAsync(Connection, cancellationToken));
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleOptionalFailure(exception, RazerHidBackendCapability.DpiStagesRead);
        }
        finally
        {
            IsDpiStagesLoading = false;
        }
    }

    /// <summary>
    /// The mouse's DPI button cycles stages without telling the page, so the active
    /// stage is re-read while the device page is open. Stage values and the live DPI
    /// field are left alone so an edit in progress is never overwritten.
    /// </summary>
    public async Task RefreshDpiStageAsync(CancellationToken cancellationToken = default)
    {
        if (!Has(RazerHidBackendCapability.DpiStagesRead) || DpiStages.Count == 0 ||
            !IsReady || RequiresRescan || IsDpiStagesBusy ||
            DateTimeOffset.UtcNow - _lastDpiStageRefresh < DpiStageRefreshInterval)
        {
            return;
        }

        _lastDpiStageRefresh = DateTimeOffset.UtcNow;
        try
        {
            var state = await _service.GetDpiStagesAsync(Connection, cancellationToken, log: false);
            if (state.ActiveStage is < 1 || state.ActiveStage > state.Stages.Count ||
                state.Stages.Count != DpiStages.Count ||
                state.Stages.Where((stage, index) =>
                    stage.X != DpiStages[index].X || stage.Y != DpiStages[index].Y).Any())
            {
                return;
            }
            var previous = DpiStages.FirstOrDefault(row => row.Number == ActiveDpiStage);
            var followsHardware = previous is not null && DpiX == previous.X && DpiY == previous.Y;
            ActiveDpiStage = state.ActiveStage;
            _confirmedMouseDpiStages = state;
            if (followsHardware && state.Stages[state.ActiveStage - 1] is { } active &&
                (active.X != DpiX || active.Y != DpiY))
            {
                DpiX = active.X;
                DpiY = active.Y;
                UpdateBasic(basic => basic with { DpiX = active.X, DpiY = active.Y });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or
            IOException or InvalidOperationException or NotSupportedException or InvalidDataException)
        {
            // A readout miss is expected on a sleeping wireless mouse and stays silent.
        }
    }

    /// <summary>Applies one stage immediately, the way the hardware DPI button does.</summary>
    public async Task SwitchDpiStageAsync(byte stage, CancellationToken cancellationToken = default)
    {
        if (stage is < 1 || stage > DpiStages.Count)
        {
            return;
        }
        await ApplyDpiStagesAsync(stage, cancellationToken);
        if (ActiveDpiStage == stage || _confirmedMouseDpiStages is null)
        {
            return;
        }
        // The write did not land. Rebuild the rows so the radio group matches the device.
        ReplaceDpiStages(_confirmedMouseDpiStages);
    }

    [ProfileSetting("mouse.dpi-stages", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyDpiStagesAsync(CancellationToken cancellationToken = default) =>
        ApplyDpiStagesAsync(null, cancellationToken);

    private Task ApplyDpiStagesAsync(byte? targetStage, CancellationToken cancellationToken) =>
        RunWriteAsync(RazerHidBackendCapability.DpiStagesWrite,
            () => IsDpiStagesBusy, value => IsDpiStagesBusy = value,
            () => _service.RunExclusiveAsync(Connection, async token =>
            {
                // Keep write, readback and recovery on the same onboard profile.
                var profileId = await _service.ResolveActiveProfileIdAsync(
                    Connection, allowFallback: false, cancellationToken: token);
                var rows = DpiStages
                    .Select(stage => new RazerHidDpiStage(stage.Number, stage.X, stage.Y, stage.Z))
                    .ToArray();
                var activeStage = targetStage ?? ActiveDpiStage;
                if (activeStage < 1 || activeStage > rows.Length)
                {
                    throw new ArgumentOutOfRangeException(nameof(targetStage));
                }
                var previousState = _confirmedMouseDpiStages ?? new RazerHidDpiStages(ActiveDpiStage, rows);
                var previousProfile = ReadProfile(settings => settings.Viper.DpiStages);
                var previousDpiProfile = ReadProfile(settings => (settings.Viper.DpiX, settings.Viper.DpiY));
                var previousDpi = (X: _basicState?.DpiX ?? DpiX, Y: _basicState?.DpiY ?? DpiY);
                var state = new RazerHidDpiStages(activeStage, rows);
                var remembered = rows.Length > 1 ? state : _rememberedMouseDpiStages;
                var active = state.Stages[state.ActiveStage - 1];
                var applied = new ViperDpiStagesProfile
                {
                    ActiveStage = state.ActiveStage,
                    SynchronizeActiveDpi = true,
                    Stages = ToDpiStageProfiles(state),
                    RememberedActiveStage = remembered?.ActiveStage ?? 0,
                    RememberedStages = ToDpiStageProfiles(remembered),
                };
                try
                {
                    await WriteDpiStagesAndDpiAsync(state, active.X, active.Y, profileId, token);
                    await SaveProfileAsync(
                        settings =>
                        {
                            settings.Viper.DpiStages = applied;
                            settings.Viper.DpiX = active.X;
                            settings.Viper.DpiY = active.Y;
                        },
                        RevertProfile, RevertUi,
                        rollbackToken => WriteDpiStagesAndDpiAsync(
                            previousState, previousDpi.X, previousDpi.Y, profileId, rollbackToken),
                        token);
                    ReplaceDpiStages(state);
                    _rememberedMouseDpiStages = remembered;
                    (DpiX, DpiY) = (active.X, active.Y);
                    UpdateBasic(basic => basic with { DpiX = active.X, DpiY = active.Y });
                }
                catch (RazerHidSettingProfileSaveException exception)
                {
                    if (exception.RollbackFailed)
                    {
                        _confirmedMouseDpiStages = null;
                        RequiresRescan = true;
                        OnCapabilityChanged();
                    }
                    throw; // SaveProfileAsync already restored the profile and attempted hardware rollback.
                }
                catch (Exception exception)
                {
                    if (ResolveDeviceProfileSettings() is { } settings) RevertProfile(settings);
                    RevertUi();
                    try
                    {
                        await WriteDpiStagesAndDpiAsync(
                            previousState, previousDpi.X, previousDpi.Y, profileId, CancellationToken.None);
                    }
                    catch (Exception rollbackException)
                    {
                        _confirmedMouseDpiStages = null;
                        RequiresRescan = true;
                        OnCapabilityChanged();
                        throw new IOException("DPI stages could not be restored after a failed update.",
                            new AggregateException(exception, rollbackException));
                    }
                    throw;
                }

                void RevertProfile(DeviceProfileSettings settings)
                {
                    settings.Viper.DpiStages = previousProfile;
                    settings.Viper.DpiX = previousDpiProfile.DpiX;
                    settings.Viper.DpiY = previousDpiProfile.DpiY;
                }

                void RevertUi()
                {
                    ReplaceDpiStages(previousState);
                    (DpiX, DpiY) = previousDpi;
                    UpdateBasic(basic => basic with { DpiX = previousDpi.X, DpiY = previousDpi.Y });
                }
            }, cancellationToken), cancellationToken);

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
