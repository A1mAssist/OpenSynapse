using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged
{
    private byte _confirmedScrollMode;
    private bool _confirmedScrollAccelerationEnabled;
    private bool _confirmedSmartReelEnabled;
    private byte _confirmedSmartReelThreshold;
    private int _confirmedScrollFreeNotchedModeIndex;
    private byte _confirmedScrollAccelerationLevel;

    /// <summary>
    /// The class 0x03 profile dialect (DeathAdder V4 Pro) has no reset command, so the
    /// button would always fail with a device rejection.
    /// </summary>
    public async Task LoadScrollAsync(CancellationToken cancellationToken = default)
    {
        if (!IsReady || RequiresRescan || IsScrollLoading)
        {
            return;
        }
        IsScrollLoading = true;
        try
        {
            if (UsesThreeWayScroll)
                await ReadOptionalAsync(RazerHidBackendCapability.LkScrollWheelModeRead, async () =>
                    ApplyThreeWayScrollState(await _service.GetThreeWayScrollAsync(Connection, cancellationToken)));
            await ReadOptionalAsync(RazerHidBackendCapability.ScrollModeRead,
                async () =>
                {
                    ScrollMode = await _service.GetScrollModeAsync(Connection, cancellationToken);
                    _confirmedScrollMode = ScrollMode;
                });
            await ReadOptionalAsync(RazerHidBackendCapability.ScrollAccelerationRead,
                async () =>
                {
                    ScrollAccelerationEnabled = await _service.GetScrollAccelerationAsync(
                        Connection, cancellationToken);
                    _confirmedScrollAccelerationEnabled = ScrollAccelerationEnabled;
                });
            await ReadOptionalAsync(RazerHidBackendCapability.SmartReelRead,
                async () =>
                {
                    SmartReelEnabled = await _service.GetSmartReelAsync(Connection, cancellationToken);
                    _confirmedSmartReelEnabled = SmartReelEnabled;
                });
            await ReadOptionalAsync(RazerHidBackendCapability.SmartReelThresholdRead,
                async () =>
                {
                    SmartReelThreshold = await _service.GetSmartReelThresholdAsync(
                        Connection, cancellationToken);
                    _confirmedSmartReelThreshold = SmartReelThreshold;
                });
            await ReadOptionalAsync(RazerHidBackendCapability.ScrollFreeNotchedModeRead,
                async () =>
                {
                    ScrollFreeNotchedModeIndex =
                        (int)await _service.GetScrollFreeNotchedModeAsync(Connection, cancellationToken);
                    _confirmedScrollFreeNotchedModeIndex = ScrollFreeNotchedModeIndex;
                });
            await ReadOptionalAsync(RazerHidBackendCapability.ScrollTactileModeRead,
                async () => ScrollTactileMode = (byte)await _service.GetScrollTactileModeAsync(
                    Connection,
                    await _service.ResolveActiveProfileIdAsync(Connection, cancellationToken),
                    cancellationToken));
            await ReadOptionalAsync(RazerHidBackendCapability.ScrollAccelerationLevelRead,
                async () =>
                {
                    ScrollAccelerationLevel =
                        await _service.GetScrollVirtualAccelerationLevelAsync(
                            Connection, cancellationToken);
                    _confirmedScrollAccelerationLevel = ScrollAccelerationLevel;
                });
            RefreshScrollWheelModeSelection();
        }
        finally
        {
            IsScrollLoading = false;
        }
    }

    [ProfileSetting("mouse.scroll-free-notched", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyScrollFreeNotchedModeAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.ScrollFreeNotchedModeWrite,
            () => IsScrollFreeNotchedBusy, value => IsScrollFreeNotchedBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                var target = (RazerScrollFreeNotchedMode)ScrollFreeNotchedModeIndex;
                var previous = (RazerScrollFreeNotchedMode)_confirmedScrollFreeNotchedModeIndex;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Viper.ScrollFreeNotched, profile);
                var update = UsesIndependentSmartReel
                    ? await _service.ApplyScrollSettingAsync(Connection, RazerHidBackendCapability.ScrollFreeNotchedModeWrite, (byte)target, cancellationToken)
                    : null;
                if (update is null) await _service.SetScrollFreeNotchedModeAsync(Connection, target, cancellationToken);
                if (update is null && Has(RazerHidBackendCapability.ScrollFreeNotchedModeRead))
                    await TryReadbackAsync(async () => ScrollFreeNotchedModeIndex =
                        (int)await _service.GetScrollFreeNotchedModeAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.ScrollFreeNotched =
                        target == RazerScrollFreeNotchedMode.FreeSpinMode,
                    settings => settings.Viper.ScrollFreeNotched = previousProfile,
                    () => ScrollFreeNotchedModeIndex = (int)previous,
                    token => update is null ? _service.SetScrollFreeNotchedModeAsync(Connection, previous, token)
                        : _service.RestoreScrollSettingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedScrollFreeNotchedModeIndex = ScrollFreeNotchedModeIndex;
                RefreshScrollWheelModeSelection();
                ScrollWheelModeStatusText = AppStrings.Text("RazerHidScrollModeApplied");
            }, cancellationToken), cancellationToken);

    [ProfileSetting("mouse.scroll-acceleration-level", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyScrollAccelerationLevelAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.ScrollAccelerationLevelWrite,
            () => IsScrollAccelerationLevelBusy, value => IsScrollAccelerationLevelBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                var target = ScrollAccelerationLevel;
                var previous = _confirmedScrollAccelerationLevel;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Viper.ScrollAccelerationLevel, profile);
                var update = UsesIndependentSmartReel
                    ? await _service.ApplyScrollSettingAsync(Connection, RazerHidBackendCapability.ScrollAccelerationLevelWrite, target, cancellationToken)
                    : null;
                if (update is null) await _service.SetScrollVirtualAccelerationLevelAsync(Connection, target, cancellationToken);
                if (update is null && Has(RazerHidBackendCapability.ScrollAccelerationLevelRead))
                    await TryReadbackAsync(async () => ScrollAccelerationLevel =
                        await _service.GetScrollVirtualAccelerationLevelAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.ScrollAccelerationLevel = ScrollAccelerationLevel,
                    settings => settings.Viper.ScrollAccelerationLevel = previousProfile,
                    () => ScrollAccelerationLevel = previous,
                    token => update is null ? _service.SetScrollVirtualAccelerationLevelAsync(Connection, previous, token)
                        : _service.RestoreScrollSettingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedScrollAccelerationLevel = ScrollAccelerationLevel;
            }, cancellationToken), cancellationToken);

    [ProfileSetting("mouse.scroll-mode", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyScrollModeAsync(CancellationToken cancellationToken = default) =>
        UsesThreeWayScroll
            ? ApplyThreeWayScrollSelectionAsync((RazerScrollTactileMode)ScrollMode, null, cancellationToken)
            : RunWriteAsync(RazerHidBackendCapability.ScrollModeWrite,
            () => IsScrollModeBusy, value => IsScrollModeBusy = value,
            async () =>
            {
                var target = ScrollMode;
                var previous = _confirmedScrollMode;
                var previousProfile = ReadProfile(settings => settings.Viper.ScrollMode);
                await _service.SetScrollModeAsync(Connection, target, cancellationToken);
                if (Has(RazerHidBackendCapability.ScrollModeRead))
                    await TryReadbackAsync(async () =>
                        ScrollMode = await _service.GetScrollModeAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.ScrollMode = ToProfileScrollMode(ScrollMode),
                    settings => settings.Viper.ScrollMode = previousProfile,
                    () => ScrollMode = previous,
                    token => _service.SetScrollModeAsync(Connection, previous, token),
                    cancellationToken);
                _confirmedScrollMode = ScrollMode;
            }, cancellationToken);

    [ProfileSetting("mouse.scroll-acceleration", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyScrollAccelerationAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.ScrollAccelerationWrite,
            () => IsScrollAccelerationBusy, value => IsScrollAccelerationBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                var target = ScrollAccelerationEnabled;
                var previous = _confirmedScrollAccelerationEnabled;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Viper.ScrollAccelerationEnabled, profile);
                var update = UsesIndependentSmartReel
                    ? await _service.ApplyScrollSettingAsync(Connection, RazerHidBackendCapability.ScrollAccelerationWrite, target ? (byte)1 : (byte)0, cancellationToken)
                    : null;
                if (update is null) await _service.SetScrollAccelerationAsync(Connection, target, cancellationToken);
                if (update is null && Has(RazerHidBackendCapability.ScrollAccelerationRead))
                    await TryReadbackAsync(async () => ScrollAccelerationEnabled =
                        await _service.GetScrollAccelerationAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.ScrollAccelerationEnabled = ScrollAccelerationEnabled,
                    settings => settings.Viper.ScrollAccelerationEnabled = previousProfile,
                    () => ScrollAccelerationEnabled = previous,
                    token => update is null ? _service.SetScrollAccelerationAsync(Connection, previous, token)
                        : _service.RestoreScrollSettingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedScrollAccelerationEnabled = ScrollAccelerationEnabled;
            }, cancellationToken), cancellationToken);

    [ProfileSetting("mouse.smart-reel", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplySmartReelAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.SmartReelWrite,
            () => IsSmartReelBusy, value => IsSmartReelBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                var target = SmartReelEnabled;
                var previous = _confirmedSmartReelEnabled;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Viper.SmartReelEnabled, profile);
                var update = UsesIndependentSmartReel
                    ? await _service.ApplyScrollSettingAsync(Connection, RazerHidBackendCapability.SmartReelWrite, target ? (byte)1 : (byte)0, cancellationToken)
                    : null;
                if (update is null) await _service.SetSmartReelAsync(Connection, target, cancellationToken);
                if (update is null && Has(RazerHidBackendCapability.SmartReelRead))
                    await TryReadbackAsync(async () =>
                        SmartReelEnabled = await _service.GetSmartReelAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.SmartReelEnabled = SmartReelEnabled,
                    settings => settings.Viper.SmartReelEnabled = previousProfile,
                    () => SmartReelEnabled = previous,
                    token => update is null ? _service.SetSmartReelAsync(Connection, previous, token)
                        : _service.RestoreScrollSettingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedSmartReelEnabled = SmartReelEnabled;
            }, cancellationToken), cancellationToken);

    [ProfileSetting("mouse.smart-reel-threshold", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplySmartReelThresholdAsync(CancellationToken cancellationToken = default) =>
        !CanEditSmartReelThreshold ? Task.CompletedTask : RunWriteAsync(RazerHidBackendCapability.SmartReelThresholdWrite,
            () => IsSmartReelThresholdBusy, value => IsSmartReelThresholdBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                var target = SmartReelThreshold;
                var previous = _confirmedSmartReelThreshold;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Viper.SmartReelThreshold, profile);
                RazerMouseScrollValueUpdate? update = null;
                try
                {
                    if (UsesScrollLevelPresets)
                        update = await _service.ApplyScrollSettingAsync(Connection, RazerHidBackendCapability.SmartReelThresholdWrite, target, cancellationToken);
                    else await _service.SetSmartReelThresholdAsync(Connection, target, cancellationToken);
                }
                catch
                {
                    SmartReelThreshold = previous;
                    throw;
                }
                if (update is null && Has(RazerHidBackendCapability.SmartReelThresholdRead))
                    await TryReadbackAsync(async () => SmartReelThreshold =
                        await _service.GetSmartReelThresholdAsync(Connection, cancellationToken));
                await SaveProfileAsync(
                    settings => settings.Viper.SmartReelThreshold = SmartReelThreshold,
                    settings => settings.Viper.SmartReelThreshold = previousProfile,
                    () => SmartReelThreshold = previous,
                    token => update is null ? _service.SetSmartReelThresholdAsync(Connection, previous, token)
                        : _service.RestoreScrollSettingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedSmartReelThreshold = SmartReelThreshold;
            }, cancellationToken), cancellationToken);

    public async Task LoadKeyswitchAsync(CancellationToken cancellationToken = default)
    {
        if (!CanUse(RazerHidBackendCapability.KeyswitchOptimizationRead) || IsKeyswitchLoading)
        {
            return;
        }
        IsKeyswitchLoading = true;
        try
        {
            KeyswitchOptimization = await _service.GetKeyswitchOptimizationAsync(Connection, cancellationToken);
            _confirmedKeyswitch = KeyswitchOptimization;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleOptionalFailure(exception, RazerHidBackendCapability.KeyswitchOptimizationRead);
        }
        finally
        {
            IsKeyswitchLoading = false;
        }
    }

    [ProfileSetting("keyboard.keyswitch", DeviceCategory.Keyboard)]
    public Task ApplyKeyswitchAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.KeyswitchOptimizationWrite,
            () => IsKeyswitchBusy, value => IsKeyswitchBusy = value,
            async () =>
            {
                var previous = _confirmedKeyswitch ?? KeyswitchOptimization;
                var previousProfile = ReadProfile(settings => settings.Keyboard.SwitchType);
                await _service.SetKeyswitchOptimizationAsync(Connection, KeyswitchOptimization, cancellationToken);
                if (Has(RazerHidBackendCapability.KeyswitchOptimizationRead))
                    KeyswitchOptimization = await _service.GetKeyswitchOptimizationAsync(Connection, cancellationToken);
                await SaveProfileAsync(
                    settings => settings.Keyboard.SwitchType = KeyswitchOptimization.ToString(),
                    settings => settings.Keyboard.SwitchType = previousProfile,
                    () => KeyswitchOptimization = previous,
                    token => _service.SetKeyswitchOptimizationAsync(Connection, previous, token),
                    cancellationToken);
                _confirmedKeyswitch = KeyswitchOptimization;
            }, cancellationToken);

    [NotProfileScoped]
    public Task SetFnPrimaryAsync(bool fnFunctionsArePrimary, CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.FnPrimaryWrite,
            () => IsFnBusy, value => IsFnBusy = value,
            async () =>
            {
                await _service.SetFnPrimaryAsync(Connection, fnFunctionsArePrimary, cancellationToken);
                var settings = _getMachineSettings?.Invoke();
                if (settings is null || _saveMachineSettingsAsync is null)
                {
                    return;
                }

                var previous = settings.FnKeyPrimary;
                settings.FnKeyPrimary = fnFunctionsArePrimary;
                try
                {
                    if (!await _saveMachineSettingsAsync(cancellationToken))
                    {
                        throw new InvalidOperationException(
                            AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                    }
                }
                catch
                {
                    settings.FnKeyPrimary = previous;
                    try
                    {
                        await _service.SetFnPrimaryAsync(
                            Connection,
                            previous ?? !fnFunctionsArePrimary,
                            CancellationToken.None);
                    }
                    catch
                    {
                        // The save failure is the error the user must see.
                    }
                    throw;
                }
            },
            cancellationToken);

    private bool _hyperPollingIndicatorLoaded;

    private async Task LoadHyperPollingIndicatorAsync(CancellationToken cancellationToken)
    {
        if (Has(RazerHidBackendCapability.HyperPollingIndicatorWrite) && !IsHyperPollingBusy && !_hyperPollingIndicatorLoaded)
        {
            var mode = await _service.GetHyperPollingIndicatorAsync(Connection, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // A choice made during the initial read is a draft, not stale device state.
            if (!_hyperPollingIndicatorLoaded) HyperPollingIndicatorMode = mode;
            _hyperPollingIndicatorLoaded = true;
        }
    }

    public Task SetHyperPollingIndicatorAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.HyperPollingIndicatorWrite,
            () => IsHyperPollingBusy, value => IsHyperPollingBusy = value,
            () => _service.SetHyperPollingIndicatorAsync(Connection, HyperPollingIndicatorMode, cancellationToken),
            cancellationToken);

    public Task PairHyperPollingAsync(ushort mouseProductId, CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.HyperPollingPairWrite,
            () => IsHyperPollingBusy, value => IsHyperPollingBusy = value,
            () => _service.PairHyperPollingAsync(Connection, mouseProductId, cancellationToken),
            cancellationToken);

    public Task UnpairHyperPollingAsync(ushort mouseProductId, CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.HyperPollingUnpairWrite,
            () => IsHyperPollingBusy, value => IsHyperPollingBusy = value,
            () => _service.UnpairHyperPollingAsync(Connection, mouseProductId, cancellationToken),
            cancellationToken);


    /// <summary>
    /// Sweeps the read-only command space and writes the accepted commands to a file, so an
    /// unlisted device can be mapped without a packet capture.
    /// </summary>
    public async Task<string> ExportCommandScanAsync(CancellationToken cancellationToken = default)
    {
        if (!IsReady)
        {
            throw new InvalidOperationException("The device feature endpoint is not resolved.");
        }

        IsScrollLoading = true;
        try
        {
            var scan = await _service.ScanCommandSpaceAsync(Connection, cancellationToken);
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "OpenSynapse");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(
                directory,
                $"hid-scan-{Connection.Definition.ProductId:X4}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(path, scan, cancellationToken);
            return path;
        }
        finally
        {
            IsScrollLoading = false;
        }
    }
}
