using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Applies the persisted mouse, keyboard, and lighting settings through the same
/// RazerHid commands the device page uses. Mapping stays with its owner.
/// </summary>
public sealed partial class RazerHidProfileApplier : IDeviceProfileApplier
{
    internal const string ConnectionNotReadyMessage =
        "The RazerHid connection is not ready; the saved profile will apply when it reconnects.";

    private static readonly DeviceCategory[] SupportedCategories =
        [DeviceCategory.Mouse, DeviceCategory.Keyboard, DeviceCategory.Accessory];
    private readonly Func<DeviceDescriptor, RazerHidDeviceConnection?> _resolveConnection;
    private readonly RazerHidDeviceService _service;
    private readonly Func<bool>? _isLightingSuspended;
    private readonly KeyboardMappingStartupPolicy? _keyboardMappingPolicy;
    private readonly RazerMouseDockLightingController? _mouseDockLighting;
    private readonly RazerCommandDialRuntimeHost? _commandDialHost;

    public RazerHidProfileApplier(
        RazerHidDeviceService service,
        Func<DeviceDescriptor, RazerHidDeviceConnection?> resolveConnection,
        Func<bool>? isLightingSuspended = null,
        KeyboardMappingStartupPolicy? keyboardMappingPolicy = null)
        : this(service, resolveConnection, isLightingSuspended, keyboardMappingPolicy, null)
    {
    }

    internal RazerHidProfileApplier(
        RazerHidDeviceService service,
        Func<DeviceDescriptor, RazerHidDeviceConnection?> resolveConnection,
        Func<bool>? isLightingSuspended,
        KeyboardMappingStartupPolicy? keyboardMappingPolicy,
        RazerMouseDockLightingController? mouseDockLighting,
        RazerCommandDialRuntimeHost? commandDialHost = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _resolveConnection = resolveConnection ?? throw new ArgumentNullException(nameof(resolveConnection));
        _isLightingSuspended = isLightingSuspended;
        _keyboardMappingPolicy = keyboardMappingPolicy;
        _mouseDockLighting = mouseDockLighting;
        _commandDialHost = commandDialHost;
    }

    public IReadOnlyCollection<DeviceCategory> Categories => SupportedCategories;

    public bool Accepts(DeviceDescriptor device) =>
        !device.Id.StartsWith("ble:", StringComparison.OrdinalIgnoreCase) &&
        (device.Category != DeviceCategory.Accessory ||
         device.ProductId == LeviathanV2XProtocol.ProductId ||
         _mouseDockLighting is not null && device.ProductId == 0x007E);

    // Refreshing the table enters keyboard driver mode; unrelated or unchanged
    // settings keep its cache.
    internal static bool ShouldRefreshMappings(ProfileDeviceApplyResult result) =>
        result.Status != ProfileDeviceApplyStatus.Skipped &&
        result.Items.Any(item => item.Changed &&
            item.Status != ProfileSettingApplyStatus.Skipped &&
            (item.Key == "mapping" || item.Key.StartsWith("mapping.", StringComparison.Ordinal) ||
             item.Key is "mouse.onboard-profile" or "keyboard.gamepad-remap"));

    public Task<ProfileDeviceApplyResult> ApplyAsync(
        DeviceProfileApplyContext context,
        CancellationToken cancellationToken) => ApplyCoreAsync(context, cancellationToken, lightingOnly: false);

    internal Task<ProfileDeviceApplyResult> ApplyLightingOnlyAsync(
        DeviceProfileApplyContext context,
        CancellationToken cancellationToken) => ApplyCoreAsync(context, cancellationToken, lightingOnly: true);

    private async Task<ProfileDeviceApplyResult> ApplyCoreAsync(
        DeviceProfileApplyContext context, CancellationToken cancellationToken, bool lightingOnly)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Device.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.Accessory) ||
            context.Device.Category == DeviceCategory.Accessory &&
            context.Device.ProductId != LeviathanV2XProtocol.ProductId &&
            (_mouseDockLighting is null || context.Device.ProductId != 0x007E))
        {
            return new ProfileDeviceApplyResult(context.Device.Id, ProfileDeviceApplyStatus.Skipped, []);
        }

        var connection = _resolveConnection(context.Device);
        if (connection is null || !connection.IsReady ||
            RazerPeripheralFirmwareMaintenance.IsMaintained(connection.Definition.ProductId, connection.InstanceId))
        {
            _keyboardMappingReplays.TryRemove(context.Device.Id, out _);
            if (connection is not null) _keyboardMappingReplays.TryRemove(connection.InstanceId, out _);
            // A wireless mouse that is asleep keeps its receiver enumerated. That is
            // an idle device, not a failed profile: telemetry already treats it the
            // same way, and the diagnostics card owns the unresolved-channel warning.
            return new ProfileDeviceApplyResult(
                context.Device.Id,
                ProfileDeviceApplyStatus.Skipped,
                [new ProfileSettingApplyResult("device", ProfileSettingApplyStatus.Skipped,
                    ConnectionNotReadyMessage)]);
        }

        using var maintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(
            connection.Definition.ProductId, connection.InstanceId);
        if (maintenance is null)
            return new(context.Device.Id, ProfileDeviceApplyStatus.Skipped,
                [new("device", ProfileSettingApplyStatus.Skipped, "The device is paused for its official firmware updater.")]);
        if (context.Device.ProductId == LeviathanV2XProtocol.ProductId)
        {
            if (lightingOnly)
                return new(context.Device.Id, ProfileDeviceApplyStatus.Skipped, []);
            var audio = _service.CreateLeviathanV2XAudio(connection);
            return audio is null
                ? new(context.Device.Id, ProfileDeviceApplyStatus.Failed,
                    [new("leviathan.audio", ProfileSettingApplyStatus.Failed,
                        "The Leviathan audio interface is unavailable.")])
                : await _service.RunExclusiveAsync(
                    connection,
                    token => LeviathanV2XAudioProfileApplier.ApplyAsync(
                        audio, context.Document, context.Device, context.PowerSource, token),
                    cancellationToken).ConfigureAwait(false);
        }
        if (lightingOnly)
        {
            var lighting = new List<ProfileSettingApplyResult>();
            await _service.RunExclusiveAsync(connection, async token =>
            {
                await ApplyLightingAsync(context, connection, lighting, token);
                return true;
            }, cancellationToken);
            return new(context.Device.Id, lighting.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
                ? ProfileDeviceApplyStatus.Failed : ProfileDeviceApplyStatus.Applied, lighting);
        }
        ProfileDeviceApplyResult? result = null;
        var hardwareStarted = false;
        async Task<ProfileDeviceApplyResult> ApplyHardwareAsync()
        {
            hardwareStarted = true;
            return result = await _service.RunExclusiveAsync(
                connection, token => ApplyLockedAsync(context, connection, token), cancellationToken);
        }
        if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is null)
        {
            var applied = await ApplyHardwareAsync();
            if (context.Device.Category == DeviceCategory.Keyboard && !connection.UsesHostKeyboard && _keyboardMappingPolicy is not null &&
                KeyboardMappingsApplied(applied.Items))
            {
                try { await _keyboardMappingPolicy.MarkAppliedAsync(connection.InstanceId, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    return applied with { Status = ProfileDeviceApplyStatus.Failed,
                        Items = [.. applied.Items, Failed("mapping.startup-state", exception)] };
                }
            }
            return applied;
        }
        // The input gate precedes the HID gate, so a held clutch cannot deadlock or overwrite the new profile's DPI.
        Exception? mappingError = null;
        try
        {
            result = await _service.ApplyLegacyMouseProfileAsync(connection, context.Profile.Viper.ButtonMappings ?? [],
                ApplyHardwareAsync, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && (!hardwareStarted || result is not null))
        {
            mappingError = exception;
            result ??= await ApplyHardwareAsync();
        }
        if (result!.Items.Any(item => item.Key == "mouse.onboard-profile" &&
            item.Status is not (ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified)))
            return result;
        var items = result.Items.ToList();
        items.Add(mappingError is null ? new("mapping", ProfileSettingApplyStatus.Applied) :
            new("mapping", ProfileSettingApplyStatus.Failed, mappingError.Message));
        return result with { Items = items, Status = items.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed : ProfileDeviceApplyStatus.Applied };
    }

    private async Task<ProfileDeviceApplyResult> ApplyLockedAsync(
        DeviceProfileApplyContext context,
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        var results = new List<ProfileSettingApplyResult>();
        if (context.PreserveOnboardSelection)
        {
            if (Has(connection, RazerHidBackendCapability.OnboardProfileRead) &&
                !_service.HasManualOnboardSelection(connection.InstanceId))
            {
                try
                {
                    await _service.GetActiveOnboardProfileIdAsync(connection, cancellationToken);
                }
                catch (Exception exception) when (exception is RazerDeviceTimeoutException or
                    RazerCommandRejectedException or RazerReportMismatchException or
                    NotSupportedException or InvalidOperationException or IOException)
                {
                    // An optional status read must not block devices without this command.
                }
            }
            if (_service.HasManualOnboardSelection(connection.InstanceId))
                return new(context.Device.Id, ProfileDeviceApplyStatus.Skipped,
                    [new("mouse.onboard-profile", ProfileSettingApplyStatus.Skipped,
                        "The device's manually selected onboard profile is kept until a software profile is applied.")]);
        }
        else
        {
            _service.ClearManualOnboardSelection(connection.InstanceId);
        }

        // Select the destination before any DPI, mapping or lighting writes reach its active slot.
        if (context.Device.Category == DeviceCategory.Mouse &&
            !await ApplyOnboardProfileAsync(context.Profile.Viper, connection, results, cancellationToken))
            return new(context.Device.Id,
                results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
                    ? ProfileDeviceApplyStatus.Failed : ProfileDeviceApplyStatus.Skipped, results);

        if (context.Device.Category == DeviceCategory.Mouse)
        {
            await ApplyMouseAsync(context, connection, results, cancellationToken);
        }
        else if (context.Device.Category == DeviceCategory.Keyboard)
        {
            var keyboard = context.Profile.Keyboard;
            if (context.IsAutomatic && HasMappingSettings(keyboard) && DeferKeyboard(connection))
            {
                await ApplyLightingAsync(context, connection, results, cancellationToken);
                return new(context.Device.Id, results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
                    ? ProfileDeviceApplyStatus.Failed : ProfileDeviceApplyStatus.Skipped, [.. results, KeyboardDeferred]);
            }
            var hasMappings = keyboard.ButtonMappings is { Count: > 0 };
            var applyMappings = connection.UsesHostKeyboard || !hasMappings ||
                !context.IsAutomatic || _keyboardMappingPolicy?.TryBegin(connection.InstanceId) != false;
            var unchangedMappings = !connection.UsesHostKeyboard && applyMappings && context.IsAutomatic &&
                (hasMappings || RazerHidDeviceService.UsesHostKeypadMapping(connection)) &&
                await KeyboardMappingsUnchangedAsync(connection, keyboard,
                    ProfileResolver.ResolveDeviceExtras(
                        context.Document, context.Device, context.Document.ActiveProfileName),
                    results, cancellationToken);
            if (results.Any(MappingFailed)) return new(context.Device.Id, ProfileDeviceApplyStatus.Failed, results);
            if (unchangedMappings) applyMappings = false;
            if (applyMappings) _keyboardMappingReplays.TryRemove(connection.InstanceId, out _);
            if (applyMappings && RazerHidDeviceService.SupportsKeyboardMappingSlots(connection) &&
                (hasMappings || keyboard.MappingOnboardProfileId.HasValue))
            {
                if (!await ApplySlottedKeyboardAsync(context, connection, results, cancellationToken))
                    return new(context.Device.Id, results.Contains(KeyboardDeferred) && !results.Any(MappingFailed)
                        ? ProfileDeviceApplyStatus.Skipped : ProfileDeviceApplyStatus.Failed, results);
            }
            else
            {
                await ApplyKeyboardAsync(context, connection, results, applyMappings, cancellationToken);
                if (results.Contains(KeyboardDeferred)) return new(context.Device.Id, ProfileDeviceApplyStatus.Skipped, results);
            }
            if (!results.Any(MappingFailed))
                await ApplyKeyboardTriggersAsync(connection, keyboard, results, cancellationToken);
            if (applyMappings && !connection.UsesHostKeyboard) RememberKeyboardMappings(connection, keyboard, results);
            else if (unchangedMappings)
            {
                var index = results.FindIndex(item => item.Key == "mapping");
                if (index >= 0) results[index] = results[index] with
                {
                    Changed = false,
                    Error = "The keyboard mappings are already applied and unchanged.",
                };
            }
            await ApplyCommandDialAsync(context, connection, results, cancellationToken);
        }

        await ApplyLightingAsync(context, connection, results, cancellationToken);
        if (!context.PreserveOnboardSelection)
            _service.ClearManualOnboardSelection(connection.InstanceId);

        var status = results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed
            : results.Any(item => item.Status is ProfileSettingApplyStatus.Applied or
                ProfileSettingApplyStatus.AppliedUnverified)
                ? ProfileDeviceApplyStatus.Applied
                : ProfileDeviceApplyStatus.Skipped;
        return new ProfileDeviceApplyResult(context.Device.Id, status, results);
    }

    private async Task ApplyMouseAsync(
        DeviceProfileApplyContext context,
        RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        var profile = context.Profile.Viper;
        byte? dpiProfileId = null;
        async Task<byte> DpiProfileAsync(CancellationToken token)
        {
            if (dpiProfileId is byte selected) return selected;
            var resolved = await _service.ResolveActiveProfileIdAsync(
                connection, allowFallback: false, cancellationToken: token);
            dpiProfileId = resolved;
            return resolved;
        }
        if (profile.DpiStages is { } stages)
        {
            var desired = new RazerHidDpiStages(
                stages.ActiveStage,
                stages.Stages.Select(stage => new RazerHidDpiStage(
                    stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
            await ApplySettingAsync(
                results, "mouse.dpi-stages", connection,
                RazerHidBackendCapability.DpiStagesRead,
                RazerHidBackendCapability.DpiStagesWrite,
                async token => await _service.GetDpiStagesAsync(
                    connection, token, profileId: connection.Definition.GetFixedArgumentOrNull(
                        "razer_chroma_misc_get_dpi_stages", 0) ?? await DpiProfileAsync(token)),
                async (value, token) => await _service.SetDpiStagesAsync(
                    connection, value, token, connection.Definition.GetFixedArgumentOrNull(
                        "razer_chroma_misc_set_dpi_stages", 0) ?? await DpiProfileAsync(token)),
                desired, SameDpiStages, cancellationToken);
        }
        if ((profile.DpiStages is null || profile.DpiStages.SynchronizeActiveDpi) &&
            profile.DpiX is { } x && profile.DpiY is { } y)
        {
            // Razer's taskRunner applies a profile DPI with setDpiLevel and does not verify
            // it through the legacy current-DPI query. Newer middleware firmware rejects
            // that query outright (Viper V4 Pro 00E5/00E6), and the stage table may lag a
            // direct DPI write, so the write is reported as applied but unverified.
            await ApplySettingAsync(
                results, "mouse.dpi", connection,
                RazerHidBackendCapability.DpiRead,
                RazerHidBackendCapability.DpiWrite,
                async token => await _service.GetDpiAsync(connection, token, await DpiProfileAsync(token)),
                async (value, token) => _ = await _service.SetDpiAsync(
                    connection, value.X, value.Y, token, await DpiProfileAsync(token)),
                (X: x, Y: y), (left, right) => left == right, cancellationToken,
                hasRead: false);
        }

        if (profile.DynamicSensitivity is { } dynamicSensitivity)
        {
            await ApplyDynamicSensitivityAsync(dynamicSensitivity, connection, results, cancellationToken);
        }

        if (profile.PollingRateHertz is { } polling)
        {
            if (!connection.EffectivePollingRates.Contains(polling))
            {
                results.Add(new("mouse.polling-rate", ProfileSettingApplyStatus.Skipped,
                    $"Polling rate {polling} Hz is not supported by this mouse connection."));
            }
            else
            {
                await ApplySettingAsync(
                    results, "mouse.polling-rate", connection,
                    RazerHidBackendCapability.PollingRateRead,
                    RazerHidBackendCapability.PollingRateWrite,
                    token => _service.GetPollingRateAsync(connection, token),
                    async (value, token) => _ = await _service.SetPollingRateAsync(connection, value, token),
                    polling, (left, right) => left == right, cancellationToken);
            }
        }

        if (profile.IdleSeconds is { } idle)
        {
            await ApplySettingAsync(
                results, "mouse.idle-timeout", connection,
                RazerHidBackendCapability.IdleTimeoutRead,
                RazerHidBackendCapability.IdleTimeoutWrite,
                token => _service.GetIdleTimeoutAsync(connection, token),
                (value, token) => _service.SetIdleTimeoutAsync(connection, value, token),
                idle, (left, right) => left == right, cancellationToken);
        }

        if (profile.LowBatteryThresholdPercent is { } lowBattery)
        {
            await ApplySettingAsync(
                results, "mouse.low-battery", connection,
                RazerHidBackendCapability.LowBatteryThresholdRead,
                RazerHidBackendCapability.LowBatteryThresholdWrite,
                token => _service.GetLowBatteryThresholdAsync(connection, token),
                (value, token) => _service.SetLowBatteryThresholdAsync(connection, value, token),
                lowBattery, (left, right) => left == right, cancellationToken);
        }

        if (profile.BatteryChemistry is byte chemistry)
        {
            await ApplySettingAsync(
                results, "mouse.battery-chemistry", connection,
                RazerHidBackendCapability.BatteryDischargeCurveRead,
                RazerHidBackendCapability.BatteryDischargeCurveWrite,
                token => _service.GetBatteryDischargeCurveAsync(connection, token),
                (value, token) => _service.SetBatteryDischargeCurveAsync(connection, value, token),
                chemistry, (left, right) => left == right, cancellationToken);
        }

        if (profile.AutoSleepSeconds is { } autoSleep)
        {
            await ApplySettingAsync(
                results, "mouse.auto-sleep", connection,
                RazerHidBackendCapability.AutoSleepRead,
                RazerHidBackendCapability.AutoSleepWrite,
                token => _service.GetAutoSleepAsync(connection, token),
                (value, token) => _service.SetAutoSleepAsync(connection, value, token),
                autoSleep > 0, (left, right) => left == right, cancellationToken);
        }

        if (profile.ChargeLimitPercent is { } chargeLimit)
        {
            await ApplySettingAsync(
                results, "mouse.charge-limit", connection,
                RazerHidBackendCapability.BatteryChargeLimiterRead,
                RazerHidBackendCapability.BatteryChargeLimiterWrite,
                token => _service.GetBatteryChargeLimiterAsync(connection, token),
                (value, token) => _service.SetBatteryChargeLimiterAsync(
                    connection, value.Level, value.Enabled, token),
                (Level: (byte)chargeLimit, Enabled: chargeLimit > 0),
                (left, right) => left == right, cancellationToken);
        }

        // ScrollMode and ScrollFreeNotched are two names for the same firmware value on
        // devices that expose both. Applying both writes the wheel twice, so a profile
        // containing both fields visibly flips the wheel before it settles.
        var parsedScrollMode = TryParseScrollMode(profile.ScrollMode, out var scrollMode);
        var hasScrollModeWrite = Has(connection, RazerHidBackendCapability.ScrollModeWrite);
        var hasTactileModeWrite = Has(connection, RazerHidBackendCapability.ScrollTactileModeWrite);
        var hasFreeNotchedWrite = Has(connection, RazerHidBackendCapability.ScrollFreeNotchedModeWrite);
        if (RazerMouseFeatureCatalog.SupportsThreeWayScroll(connection.Definition.ProductId) &&
            (profile.ScrollModeMask is not null || parsedScrollMode || profile.ScrollFreeNotched is not null))
        {
            try
            {
                if (!Has(connection, RazerHidBackendCapability.LkScrollWheelModeWrite) || !hasScrollModeWrite)
                    throw new NotSupportedException("Three-way scroll mode is not writable.");
                await _service.ApplyThreeWayScrollAsync(connection,
                    parsedScrollMode ? (RazerScrollTactileMode)scrollMode :
                        profile.ScrollFreeNotched is { } free ? free ? RazerScrollTactileMode.FreeSpin : RazerScrollTactileMode.Tactile : null,
                    profile.ScrollModeMask, cancellationToken);
                results.Add(new ProfileSettingApplyResult("mouse.scroll-mode", ProfileSettingApplyStatus.Applied));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { results.Add(Failed("mouse.scroll-mode", exception)); }
        }
        else if (parsedScrollMode && hasScrollModeWrite)
        {
            await ApplySettingAsync(
                results, "mouse.scroll-mode", connection,
                RazerHidBackendCapability.ScrollModeRead,
                RazerHidBackendCapability.ScrollModeWrite,
                token => _service.GetScrollModeAsync(connection, token),
                (value, token) => _service.SetScrollModeAsync(connection, value, token),
                scrollMode, (left, right) => left == right, cancellationToken);
        }
        else if (hasTactileModeWrite && (profile.ScrollFreeNotched is not null || parsedScrollMode))
        {
            var tactileMode = parsedScrollMode
                ? (RazerScrollTactileMode)scrollMode
                : profile.ScrollFreeNotched == true
                    ? RazerScrollTactileMode.FreeSpin
                    : RazerScrollTactileMode.Tactile;
            try
            {
                var profileId = await _service.ResolveActiveProfileIdAsync(
                    connection, allowFallback: false, cancellationToken: cancellationToken);
                await ApplySettingAsync(
                    results, "mouse.scroll-mode", connection,
                    RazerHidBackendCapability.ScrollTactileModeRead,
                    RazerHidBackendCapability.ScrollTactileModeWrite,
                    token => _service.GetScrollTactileModeAsync(connection, profileId, token),
                    (value, token) => _service.SetScrollTactileModeAsync(connection, value, profileId, token),
                    tactileMode, (left, right) => left == right, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { results.Add(Failed("mouse.scroll-mode", exception)); }
        }
        else if (hasFreeNotchedWrite && (profile.ScrollFreeNotched is not null || parsedScrollMode))
        {
            await ApplySettingAsync(
                results, "mouse.scroll-free-notched", connection,
                RazerHidBackendCapability.ScrollFreeNotchedModeRead,
                RazerHidBackendCapability.ScrollFreeNotchedModeWrite,
                token => _service.GetScrollFreeNotchedModeAsync(connection, token),
                (value, token) => _service.SetScrollFreeNotchedModeAsync(connection, value, token),
                (profile.ScrollFreeNotched ?? (scrollMode == 1))
                    ? RazerScrollFreeNotchedMode.FreeSpinMode
                    : RazerScrollFreeNotchedMode.NotchedMode,
                (left, right) => left == right, cancellationToken);
        }
        else if (hasScrollModeWrite && profile.ScrollFreeNotched is { } freeNotchedFallback)
        {
            await ApplySettingAsync(
                results, "mouse.scroll-mode", connection,
                RazerHidBackendCapability.ScrollModeRead,
                RazerHidBackendCapability.ScrollModeWrite,
                token => _service.GetScrollModeAsync(connection, token),
                (value, token) => _service.SetScrollModeAsync(connection, value, token),
                freeNotchedFallback ? (byte)1 : (byte)0,
                (left, right) => left == right, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(profile.ScrollMode) || profile.ScrollFreeNotched is not null)
        {
            results.Add(new ProfileSettingApplyResult(
                "mouse.scroll-mode",
                ProfileSettingApplyStatus.Failed,
                parsedScrollMode ? "Scroll mode is not writable." : "Unknown scroll mode."));
        }

        if (profile.ScrollAccelerationEnabled is { } acceleration)
        {
            await ApplySettingAsync(
                results, "mouse.scroll-acceleration", connection,
                RazerHidBackendCapability.ScrollAccelerationRead,
                RazerHidBackendCapability.ScrollAccelerationWrite,
                token => _service.GetScrollAccelerationAsync(connection, token),
                (value, token) => _service.SetScrollAccelerationAsync(connection, value, token),
                acceleration, (left, right) => left == right, cancellationToken);
        }

        if (profile.ScrollAccelerationLevel is { } accelerationLevel)
        {
            await ApplySettingAsync(
                results, "mouse.scroll-acceleration-level", connection,
                RazerHidBackendCapability.ScrollAccelerationLevelRead,
                RazerHidBackendCapability.ScrollAccelerationLevelWrite,
                token => _service.GetScrollVirtualAccelerationLevelAsync(connection, token),
                (value, token) => _service.SetScrollVirtualAccelerationLevelAsync(connection, value, token),
                (byte)accelerationLevel, (left, right) => left == right, cancellationToken);
        }

        if (profile.SmartReelEnabled is { } smartReel)
        {
            await ApplySettingAsync(
                results, "mouse.smart-reel", connection,
                RazerHidBackendCapability.SmartReelRead,
                RazerHidBackendCapability.SmartReelWrite,
                token => _service.GetSmartReelAsync(connection, token),
                (value, token) => _service.SetSmartReelAsync(connection, value, token),
                smartReel, (left, right) => left == right, cancellationToken);
        }

        if (profile.SmartReelThreshold is { } smartReelThreshold)
        {
            await ApplySettingAsync(
                results, "mouse.smart-reel-threshold", connection,
                RazerHidBackendCapability.SmartReelThresholdRead,
                RazerHidBackendCapability.SmartReelThresholdWrite,
                token => _service.GetSmartReelThresholdAsync(connection, token),
                (value, token) => _service.SetSmartReelThresholdAsync(connection, value, token),
                (byte)smartReelThreshold, (left, right) => left == right, cancellationToken);
        }

        if (profile.HapticScroll is not null || profile.HapticScrollLevel is not null)
        {
            await ApplyHapticScrollAsync(connection, profile, results, cancellationToken);
        }

        if (profile.SmartDimming is { } smartDimming)
        {
            await ApplySmartDimmingAsync(connection, smartDimming, results, cancellationToken);
        }

        if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is null)
        {
            var mappings = profile.ButtonMappings?.ToList() ?? [];
            var active = context.Document.Profiles[context.Document.ActiveProfileName];
            foreach (var macro in active.Macros.Concat(active.SystemMacros).Where(macro => macro.Enabled))
            foreach (var trigger in macro.AllTriggers.Where(trigger => trigger.Input.Kind == MacroInputKind.MouseWheel))
            {
                var binding = trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
                if (binding is null || string.IsNullOrWhiteSpace(binding.InstanceId) ||
                    !StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, connection.InstanceId) ||
                    RazerProductAliases.Canonical(binding.ProductId) != RazerProductAliases.Canonical(connection.Definition.ProductId) ||
                    RazerMouseMacroTriggerResolver.Resolve(connection.Definition.ProductId, binding.ButtonId,
                        RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(connection.Definition.ProductId))?.Kind != MacroInputKind.MouseWheel)
                    continue;
                // Older profiles saved the firmware turbo even for a once-only software shortcut.
                mappings.RemoveAll(mapping => mapping.ButtonId == binding.ButtonId && (mapping.Mode ?? 0) == binding.Layer);
                mappings.Add(new()
                {
                    ButtonId = binding.ButtonId, Mode = binding.Layer,
                    FunctionId = RazerHidMappingFunctions.ButtonCode,
                    FunctionData = [RazerSoftwareMacroAssignmentPolicy.SelfMappingButtonCode(trigger.Input, binding.ButtonId)],
                });
            }
            if (mappings.Count > 0)
                await ApplyButtonMappingsAsync(connection, mappings, results, cancellationToken);
        }
    }

    private async Task<bool> ApplyOnboardProfileAsync(
        MouseProfileSettings profile, RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results, CancellationToken cancellationToken)
    {
        if (profile.ActiveOnboardProfileId is not { } onboardProfile) return true;
        var ids = await TryReadOnboardProfileIdsAsync(connection, cancellationToken);
        if (ids is { Count: > 0 } && !ids.Contains((byte)onboardProfile))
        {
            results.Add(new("mouse.onboard-profile", ProfileSettingApplyStatus.Failed,
                $"Onboard profile {onboardProfile} is not present on this device."));
            return false;
        }
        await ApplySettingAsync(
            results, "mouse.onboard-profile", connection,
            RazerHidBackendCapability.OnboardProfileRead,
            RazerHidBackendCapability.OnboardProfileWrite,
            token => _service.GetActiveOnboardProfileIdAsync(connection, token),
            (value, token) => _service.SetActiveOnboardProfileIdAsync(connection, value, token),
            (byte)onboardProfile, (left, right) => left == right, cancellationToken,
            writeConfirms: RazerHidDeviceService.ConfirmsProfileSwitch(connection.Definition.ProductId));
        // A missing destination blocks the whole mouse profile, not an optional setting.
        if (results[^1].Status == ProfileSettingApplyStatus.Skipped)
            results[^1] = results[^1] with { Status = ProfileSettingApplyStatus.Failed };
        return results[^1].Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified;
    }

    /// <summary>
    /// A persisted active id is advisory: after a profile is deleted it may no longer
    /// exist. Treat an unavailable list as unknown so older devices keep working.
    /// </summary>
    private async Task<IReadOnlyList<byte>?> TryReadOnboardProfileIdsAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (!Has(connection, RazerHidBackendCapability.OnboardProfileRead))
        {
            return null;
        }

        try
        {
            return await _service.GetOnboardProfileIdsAsync(connection, cancellationToken);
        }
        catch (Exception exception) when (
            exception is RazerDeviceTimeoutException or RazerCommandRejectedException or
                RazerReportMismatchException or NotSupportedException or
                InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private async Task ApplyButtonMappingsAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyCollection<ButtonMappingProfile> mappings,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken,
        RazerKeyboardMappingTransaction? transaction = null,
        bool automatic = false)
    {
        if (!Has(connection, RazerHidBackendCapability.MappingRead))
        {
            results.Add(Unsupported("mapping", RazerHidBackendCapability.MappingRead));
            return;
        }
        if (!Has(connection, RazerHidBackendCapability.MappingWrite))
        {
            results.Add(Unsupported("mapping", RazerHidBackendCapability.MappingWrite));
            return;
        }

        var sessionStarted = false;
        try
        {
            var resolved = new List<RazerHidButtonAssignment>();
            foreach (var mapping in mappings)
            {
                if (!RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(
                        connection.Definition.ProductId,
                        mapping.ButtonId,
                        mapping.Extra,
                        out var buttonId))
                {
                    results.Add(new ProfileSettingApplyResult(
                        $"mapping.{mapping.Mode ?? 0}.{mapping.ButtonId}",
                        ProfileSettingApplyStatus.Skipped,
                        "The saved key id is not in this keyboard's firmware key table."));
                    continue;
                }

                var mode = mapping.Mode ?? 0;
                if (mapping.FunctionId is not { } functionId)
                {
                    results.Add(new ProfileSettingApplyResult(
                        $"mapping.{mode}.{buttonId}", ProfileSettingApplyStatus.Skipped,
                        "The mapping has no raw assignment to apply."));
                    continue;
                }

                RazerAnalogActuation? actuation = null;
                if (mapping.AnalogActuationThreshold is { } press &&
                    mapping.AnalogReleaseThreshold is { } release)
                {
                    actuation = new RazerAnalogActuation(press, release);
                }
                resolved.Add(new(buttonId, mode, functionId, mapping.FunctionData?.ToArray() ?? []) { Actuation = actuation });
            }

            if (resolved.Count == 0) return;
            if (transaction is not null && resolved.DistinctBy(item => (item.Mode, item.ButtonId)).Count() != resolved.Count)
                throw new InvalidDataException("The saved mappings contain duplicate keyboard keys.");

            // On pointer keyboards 0x99 works in normal mode. Entering 0x03 releases held keys.
            var buttons = resolved.Where(item => item.Actuation.HasValue).Select(item => item.ButtonId).Distinct().ToArray();
            IReadOnlyDictionary<byte, RazerAnalogActuation>? bands = null;
            if (automatic && transaction is not null && RazerHidDeviceService.UsesOnboardProfilePointer(connection.Definition.ProductId))
            {
                bands = await _service.GetMappingActuationsAsync(connection, buttons, cancellationToken);
                foreach (var button in buttons)
                    if (!bands.ContainsKey(button))
                        throw new InvalidDataException($"Missing actuation backup for key 0x{button:X2}.");
                if (resolved.All(item => item.Actuation is null || bands[item.ButtonId] == item.Actuation) &&
                    await AssignmentsMatchAsync(connection, resolved, cancellationToken))
                {
                    results.AddRange(resolved.Select(item => Applied($"mapping.{item.Mode}.{item.ButtonId}") with { Changed = false }));
                    return;
                }
            }

            sessionStarted = true;
            await _service.RunMappingModeSessionAsync(
                connection,
                async token =>
                {
                    var currentAssignments = await ReadCurrentAssignmentsAsync(
                        connection, resolved.Select(item => (item.Mode, item.ButtonId)).ToArray(), token)
                        .ConfigureAwait(false);
                    var currentActuations = bands ?? await _service.GetMappingActuationsAsync(connection, buttons, token)
                        .ConfigureAwait(false);

                    foreach (var item in resolved)
                    {
                        var key = $"mapping.{item.Mode}.{item.ButtonId}";
                        try
                        {
                            var current = currentAssignments.TryGetValue(
                                (item.Mode, item.ButtonId), out var preloaded)
                                ? preloaded
                                : await _service.GetButtonAssignmentAsync(
                                    connection, item.ButtonId, item.Mode, token).ConfigureAwait(false);
                            var actionChanged = current.FunctionId != item.FunctionId ||
                                !current.Data.SequenceEqual(item.Data);
                            var actuationChanged = item.Actuation is { } desired &&
                                (!currentActuations.TryGetValue(item.ButtonId, out var actual) ||
                                 actual != desired);

                            if (transaction is not null && (actionChanged || actuationChanged))
                            {
                                RazerAnalogActuation? backup = null;
                                if (actuationChanged)
                                    backup = connection.Definition.ProductId is 0x0266 or 0x0282
                                        ? new(current.ThresholdL, current.ThresholdH)
                                        : currentActuations.TryGetValue(item.ButtonId, out var band) ? band
                                        : throw new InvalidDataException("The original actuation point could not be read.");
                                transaction.Record(item.ButtonId, item.Mode, current, actionChanged, backup);
                            }

                            if (actionChanged)
                            {
                                await _service.SetButtonAssignmentAsync(
                                    connection, item.ButtonId, item.Mode, item.FunctionId, item.Data, token)
                                    .ConfigureAwait(false);
                            }
                            if (actuationChanged)
                            {
                                await _service.SetMappingActuationAsync(
                                    connection, item.ButtonId, item.Mode, item.Actuation!.Value, token)
                                    .ConfigureAwait(false);
                            }

                            results.Add(Applied(key) with { Changed = actionChanged || actuationChanged });
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            results.Add(Failed(key, exception));
                            if (transaction is not null) return;
                        }
                    }
                },
                cancellationToken,
                forWrite: true, pinMappingSlot: false,
                beforeSwitch: automatic ? () => CheckKeyboardInput(connection) : null).ConfigureAwait(false);
        }
        catch (KeyboardReplayDeferredException)
        {
            results.Add(KeyboardDeferred);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed("mapping", exception) with { Changed = sessionStarted });
        }
    }

    private async Task<Dictionary<(byte Mode, byte ButtonId), RazerHidButtonAssignment>>
        ReadCurrentAssignmentsAsync(
            RazerHidDeviceConnection connection,
            IReadOnlyList<(byte Mode, byte ButtonId)> requested,
            CancellationToken cancellationToken)
    {
        var assignments = new Dictionary<(byte Mode, byte ButtonId), RazerHidButtonAssignment>();
        foreach (var group in requested.GroupBy(item => item.Mode))
        {
            try
            {
                var batch = await _service.GetButtonAssignmentsAsync(
                    connection,
                    group.Select(item => item.ButtonId).Distinct().ToArray(),
                    group.Key,
                    cancellationToken).ConfigureAwait(false);
                if (batch is null) continue;
                foreach (var (buttonId, assignment) in batch)
                {
                    assignments[(group.Key, buttonId)] = assignment;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is RazerDeviceTimeoutException or RazerCommandRejectedException or
                    RazerReportMismatchException or NotSupportedException or
                    InvalidOperationException or IOException or InvalidDataException)
            {
                // Multi-key reads are an optimization. A firmware that rejects
                // them falls back to the per-key path below.
            }
        }

        return assignments;
    }

    private async Task ApplyHapticScrollAsync(
        RazerHidDeviceConnection connection,
        MouseProfileSettings profile,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "mouse.haptic-scroll-level";
        if (!Has(connection, RazerHidBackendCapability.HapticScrollWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.HapticScrollWrite));
            return;
        }
        if (!Has(connection, RazerHidBackendCapability.HapticScrollRead))
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "Reading the current haptic stage list is required before changing its active level."));
            return;
        }

        try
        {
            await _service.RunExclusiveAsync(connection, async token =>
            {
                var profileId = await _service.ResolveActiveProfileIdAsync(
                    connection, allowFallback: false, cancellationToken: token);
                var desired = profile.HapticScroll?.Clone() ??
                    await _service.ReadHapticScrollProfileAsync(connection, profileId, includeCustom: false, cancellationToken: token);
                if (profile.HapticScroll is null) desired.ActiveStage = checked((byte)profile.HapticScrollLevel!.Value);
                await _service.ApplyHapticScrollProfileAsync(connection, desired, profileId, cancellationToken: token);
            }, cancellationToken);
            results.Add(Applied(key));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplySmartDimmingAsync(
        RazerHidDeviceConnection connection,
        MouseSmartDimmingProfile desired,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "mouse.smart-dimming";
        if (!RazerHidDeviceService.SupportsSmartDimming(connection.Definition.ProductId) ||
            !Has(connection, RazerHidBackendCapability.SmartDimmingWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.SmartDimmingWrite));
            return;
        }

        try
        {
            desired.Validate();
            var mode = desired.Mode switch
            {
                MouseSmartDimmingMode.Off => RazerSmartDimmingMode.Off,
                MouseSmartDimmingMode.Quarter => RazerSmartDimmingMode.Quarter,
                MouseSmartDimmingMode.Half => RazerSmartDimmingMode.Half,
                _ => throw new InvalidDataException("Unknown smart dimming mode."),
            };
            await _service.ApplySmartDimmingAsync(
                connection, desired.Enabled, mode, rollbackEnabled: null, cancellationToken).ConfigureAwait(false);
            results.Add(Applied(key));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private static async Task ApplySettingAsync<T>(
        List<ProfileSettingApplyResult> results,
        string key,
        RazerHidDeviceConnection connection,
        RazerHidBackendCapability readCapability,
        RazerHidBackendCapability writeCapability,
        Func<CancellationToken, Task<T>> readAsync,
        Func<T, CancellationToken, Task> writeAsync,
        T desired,
        Func<T, T, bool> equals,
        CancellationToken cancellationToken,
        bool hasRead = true,
        bool writeConfirms = false)
    {
        if (!Has(connection, writeCapability))
        {
            results.Add(Unsupported(key, writeCapability));
            return;
        }

        var canRead = hasRead && Has(connection, readCapability);
        if (canRead)
        {
            try
            {
                if (equals(await readAsync(cancellationToken), desired))
                {
                    results.Add(Applied(key));
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // The setting may still be writable when its read is unavailable.
            }
        }

        try
        {
            await writeAsync(desired, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A rejected or failed write is a real failure and must not be masked.
            results.Add(Failed(key, exception));
            return;
        }

        if (!canRead || writeConfirms)
        {
            results.Add(new ProfileSettingApplyResult(
                key,
                writeConfirms
                    ? ProfileSettingApplyStatus.Applied
                    : ProfileSettingApplyStatus.AppliedUnverified));
            return;
        }

        try
        {
            var applied = await readAsync(cancellationToken);
            results.Add(equals(applied, desired)
                ? Applied(key)
                : Mismatch(key, "read-back did not match the requested value"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is RazerCommandRejectedException or NotSupportedException)
        {
            // The write landed, but this firmware refuses the read-back query. Report the
            // setting as written but unverified instead of failing the whole profile.
            results.Add(new ProfileSettingApplyResult(
                key, ProfileSettingApplyStatus.AppliedUnverified));
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private static bool Has(RazerHidDeviceConnection connection, RazerHidBackendCapability capability) =>
        connection.Capabilities.Contains(capability);

    private static bool SameDpiStages(RazerHidDpiStages left, RazerHidDpiStages right) =>
        left.ActiveStage == right.ActiveStage &&
        left.Stages.Count == right.Stages.Count &&
        left.Stages.Zip(right.Stages).All(pair =>
            pair.First.Number == pair.Second.Number &&
            pair.First.X == pair.Second.X &&
            pair.First.Y == pair.Second.Y);

    private static bool TryParseScrollMode(string? value, out byte mode)
    {
        mode = 0;
        if (string.IsNullOrWhiteSpace(value) ||
            !Enum.TryParse<MouseScrollMode>(value, ignoreCase: true, out var parsed) ||
            !Enum.IsDefined(parsed))
        {
            return false;
        }

        mode = parsed switch
        {
            MouseScrollMode.Tactile => 0,
            MouseScrollMode.FreeSpin => 1,
            MouseScrollMode.MicroTactile => 2,
            _ => 0,
        };
        return true;
    }

    private static ProfileSettingApplyResult Applied(string key) =>
        new(key, ProfileSettingApplyStatus.Applied);

    private static ProfileSettingApplyResult Unsupported(string key, RazerHidBackendCapability capability) =>
        new(key, ProfileSettingApplyStatus.Skipped, $"Device does not support {capability}.");

    private static ProfileSettingApplyResult Mismatch(string key, string detail) =>
        new(key, ProfileSettingApplyStatus.Failed, detail);

    private static ProfileSettingApplyResult Failed(string key, Exception exception) =>
        new(key, ProfileSettingApplyStatus.Failed, exception.Message);

    private const byte ProfileId = 0x01;
}

