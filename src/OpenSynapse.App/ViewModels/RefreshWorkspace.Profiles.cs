using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.App.Runtime;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace
{
    private readonly DeviceProfileApplyCoordinator? _razerHidProfileApplier;
    private readonly RazerHidProfileApplier? _hidSettingsApplier;
    private DeviceApplicationRuleDocument? _lastRuleDocument;
    private HashSet<DeviceBindingKey>? _lastRuleDevices;
    private readonly DeviceApplicationRuleLogState _ruleLogState = new();
    private (DeviceApplicationSwitchChange Change, string? Error, long RetryAt)? _bladeRuleFailure;
    private bool _studioRebindRequested;
    private bool _resumeProfileRequested;
    private PowerSourceKind? _lastProfilePower;
    private MouseDpiReplayKind _mouseDpiReplay;
    private PackMouseProfileReplay? _packReplay;
    private bool HasProfileTargets => ActiveDescriptors.Count > 0 || _razerHid.CurrentConnections.Count > 0 ||
        _packReplay?.RuleDevices.Any() == true;

    internal void AttachPackMice(Func<IReadOnlyList<PackMouseEditor>> mice) =>
        _packReplay = new(mice, _getProfile, GetDeviceProfileName, _currentPowerSource);

    private void BeginMouseProfileReplay(PowerSourceKind power)
    {
        _mouseDpiReplay = ProfileResolver.GetMouseDpiReplay(Profile, _lastProfilePower, power,
            _profiles.IsApplicationPending, _resumeProfileRequested);
        _packReplay?.Begin(_mouseDpiReplay, _lastProfilePower, power, _resumeProfileRequested);
        _lastProfilePower = power;
        _resumeProfileRequested = false;
    }

    internal void RequestStudioRebind()
    {
        _studioRebindRequested = true;
        RequestApplicationSwitch();
    }

    [NotProfileScoped]
    private async Task ApplyDeviceApplicationRulesAsync(string? executablePath, CancellationToken token)
    {
        await _deviceOperationGate.WaitAsync(token);
        try
        {
            if (await ApplyDeviceApplicationRulesCoreAsync(executablePath, token)) RequestDeviceReadout();
        }
        finally
        {
            _deviceOperationGate.Release();
        }
    }

    [NotProfileScoped]
    private DeviceApplicationSwitchDevice[] GetApplicationRuleDevices()
    {
        return _razerHid.CurrentConnections
            .Where(IsRazerHidProfileTarget)
            .Select(connection => new DeviceApplicationSwitchDevice(
                new DeviceBindingKey(RazerHidDeviceDefinition.VendorId, connection.Definition.ProductId, connection.InstanceId),
                connection.ToDescriptor()))
            .Concat(ActiveDescriptors
                .Where(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                    device.Access == DeviceAccessState.Available)
                .Select(device => new DeviceApplicationSwitchDevice(
                    new DeviceBindingKey(device.VendorId, device.ProductId, device.Id), device)))
            .Concat(_accessories?.HeadsetRuleDevices ?? [])
            .Concat(_accessories?.KeyboardRuleDevices ?? [])
            .Concat(_packReplay?.RuleDevices ?? [])
            .DistinctBy(device => $"{device.Binding.VendorId:X4}:{device.Binding.ProductId:X4}:{device.Binding.InstanceId}",
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsRazerHidProfileTarget(RazerHidDeviceConnection connection) =>
        connection.Definition.Category is DeviceCategory.Mouse or DeviceCategory.Keyboard ||
        connection.Definition.Category == DeviceCategory.Accessory &&
        connection.Definition.ProductId == LeviathanV2XProtocol.ProductId;

    [NotProfileScoped]
    private async Task<bool> ApplyDeviceApplicationRulesCoreAsync(string? executablePath, CancellationToken token,
        List<string>? errors = null, RazerDeviceTelemetry? bladeRead = null)
    {
        if (!IsDisplayAvailable) return false;
        var bladeChanged = false;
        var connections = GetApplicationRuleDevices();
        var foregroundChanged = !StringComparer.OrdinalIgnoreCase.Equals(_lastObservedForegroundExecutablePath, executablePath);
        if (foregroundChanged) ResetRuleLightingOverride?.Invoke();
        var rules = _rulesDocument();
        var documentChanged = !ReferenceEquals(_lastRuleDocument, rules);
        var deviceSet = connections.Select(connection => connection.Binding).ToHashSet();
        var devicesChanged = _lastRuleDevices is null || !_lastRuleDevices.SetEquals(deviceSet);
        var manualChange = Interlocked.Exchange(ref _applicationSwitchRequested, 0) == 2;
        if (foregroundChanged || documentChanged || devicesChanged || manualChange || errors is not null) _bladeRuleFailure = null;
        var changes = _applicationSwitch.Update(rules, connections, Profile, executablePath,
            foregroundChanged: foregroundChanged,
            manualChange: manualChange);
        _lastObservedForegroundExecutablePath = executablePath;
        var transitionLogLevel = _ruleLogState.Observe(changes,
            foregroundChanged || documentChanged || devicesChanged || manualChange);
        if (changes.Count > 0)
        {
            var transitions = changes
                .GroupBy(change => (change.RuleId, change.ProfileName))
                .Select(group =>
                    $"{(group.Key.RuleId is null ? "restore" : "apply")} {group.Key.ProfileName} x{group.Count()}");
            _diagnosticLog.TryWrite(transitionLogLevel, "rules",
                $"foreground={(string.IsNullOrWhiteSpace(executablePath) ? "(none)" : Path.GetFileName(executablePath))}: {string.Join("; ", transitions)}");
        }
        var notifySwitch = _lastRuleDocument is not null && (foregroundChanged || documentChanged);
        _lastRuleDocument = rules;
        _lastRuleDevices = deviceSet;
        var switchErrors = errors ?? [];
        var hadFailure = false;
        var waitingForDevice = false;
        try
        {
            // Studio is shared across devices. A rule can change its output even if no
            // per-device settings changed (or only a Studio accessory is connected).
            var foreground = DeviceApplicationRuleCatalog.FindForExecutable(rules, executablePath);
            var nextStudioTarget = LightingHardwareControlPolicy.IsDisabled ? null :
                StudioLightingTarget.Resolve(Profile, foreground, IsRuleLightingOverridden?.Invoke() == true);
            var ownsLighting = nextStudioTarget?.IsRule == true;
            var entering = ownsLighting && IsRuleLightingActive?.Invoke() != true;
            var studioTargetChanged = !Nullable.Equals(nextStudioTarget, _lastStudioLightingTarget);
            var updateStudio = studioTargetChanged || _studioRebindRequested ||
                (nextStudioTarget?.PlaysEffect == true && entering);
            _studioRebindRequested = false;
            var lightingReady = true;
            var nativeDevices = connections;
            var nativeChanges = changes;
            if (connections.Any(device => device.Descriptor.ProtocolFamily == DeviceProtocolFamilies.DevicePack))
            {
                nativeDevices = connections.Where(device => device.Descriptor.ProtocolFamily != DeviceProtocolFamilies.DevicePack).ToArray();
                nativeChanges = changes.Where(change => nativeDevices.Any(d => d.Binding == change.Device)).ToArray();
            }
            if (ownsLighting && (entering || nativeChanges.Count > 0 || studioTargetChanged) && SetRuleLighting is { } enter)
            {
                var lightingTargets = entering || studioTargetChanged
                    ? nativeDevices.Select(device => device.Binding.InstanceId).ToArray()
                    : nativeChanges.Select(change => change.Device.InstanceId).ToArray();
                try
                {
                    await enter(true, lightingTargets);
                    lightingReady = IsRuleLightingActive?.Invoke() == true;
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("lighting-rules", $"takeover failed: {exception.Message}");
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    hadFailure = true;
                    lightingReady = false;
                }
            }

            if (lightingReady && updateStudio && SetStudioLightingTarget is { } setStudio)
            {
                try
                {
                    if (await setStudio(nextStudioTarget, true) is { } error)
                    {
                        _diagnosticLog.TryWrite("lighting-rules", $"profile effect skipped: {error}");
                        switchErrors.Add(error);
                        hadFailure = true;
                    }
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("lighting-rules", $"profile effect preparation failed: {exception.Message}");
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    _studioRebindRequested = true;
                    hadFailure = true;
                    lightingReady = false;
                }
            }

            foreach (var change in changes)
            {
                var device = connections.Single(item => item.Binding.Equals(change.Device));
                if (device.Descriptor.ProtocolFamily == DeviceProtocolFamilies.DevicePack)
                {
                    hadFailure |= !await _packReplay!.ApplyRuleAsync(device, change, _applicationSwitch, switchErrors, token,
                        !LightingHardwareControlPolicy.IsDisabled && foreground?.ApplyLighting == true);
                    continue;
                }
                if (Profile.Profiles.TryGetValue(change.ProfileName, out var changedDefinition) &&
                    ProfileDeviceBindings.IsExcluded(changedDefinition, change.Device))
                {
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, succeeded: true);
                    continue;
                }
                var forceLighting = IsRuleLightingActive?.Invoke() == true &&
                    (change.RuleId is null || ownsLighting);
                var headset = device.Descriptor.Category == DeviceCategory.Headset;
                if (_accessories is not null && (headset || device.Descriptor.Category == DeviceCategory.Keyboard &&
                    _accessories.OwnsKeyboardRuleDevice(change.Device)))
                {
                    var accessoryProfile = DeviceProfileSelection.For(Profile, change.ProfileName);
                    var succeeded = false;
                    try
                    {
                        var accessory = headset
                            ? await _accessories.ApplyHeadsetRuleProfileAsync(change.Device, accessoryProfile, _currentPowerSource(), token)
                            : await _accessories.ApplyKeyboardRuleProfileAsync(change.Device, accessoryProfile, _currentPowerSource(), token);
                        succeeded = accessory.Status != ProfileDeviceApplyStatus.Failed && accessory.Items.All(item => item.Error is null);
                        switchErrors.AddRange(accessory.Items.Select(item => item.Error).OfType<string>());
                    }
                    catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                    {
                        switchErrors.Add(RuntimeErrors.Format(exception));
                    }
                    if (!succeeded)
                    {
                        hadFailure = true;
                        if (switchErrors.Count == 0)
                            switchErrors.Add(AppStrings.Text("ProfileRuleState_ApplyFailed"));
                    }
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, succeeded);
                    continue;
                }
                if (DeviceProtocolFamilies.IsBlade(device.Descriptor.ProtocolFamily))
                {
                    // A partial write wakes the readout loop. Do not let its verification retry the failed write immediately.
                    var retryLater = _bladeRuleFailure is { } last && last.Change == change && Environment.TickCount64 < last.RetryAt;
                    var (succeeded, error, changed) = retryLater ? (false, _bladeRuleFailure?.Error, false) :
                        await ApplyBladeRuleProfileAsync(device.Descriptor, change.ProfileName, forceLighting, bladeRead, token);
                    if (!retryLater) _bladeRuleFailure = succeeded ? null : (change, error, Environment.TickCount64 + 1_000);
                    bladeChanged |= changed;
                    if (!succeeded)
                    {
                        switchErrors.Add(error ?? AppStrings.Text("ProfileRuleState_ApplyFailed"));
                        hadFailure = true;
                    }
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, succeeded);
                    continue;
                }

                if (_razerHidProfileApplier is null)
                {
                    switchErrors.Add(AppStrings.FormatText("RazerHidDeviceNotReady", device.Descriptor.Name));
                    hadFailure = true;
                    continue;
                }
                try { await CaptureDeviceMappingProfileAsync(change.Device, change.ProfileName, token, isAutomatic: true); }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    hadFailure = true;
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, false);
                    continue;
                }
                var selected = DeviceProfileSelection.For(Profile, change.ProfileName);
                var result = await _razerHidProfileApplier.ApplyAsync(
                    selected, [device.Descriptor], _currentPowerSource(), token,
                    forceLighting: forceLighting, isAutomatic: true, mouseDpiReplay: MouseDpiReplayKind.Rule);
                switchErrors.AddRange(result.Errors);
                if (!result.Succeeded) hadFailure = true;
                // A skipped device with a reason (an asleep wireless mouse) did not
                // receive the profile; keep the rule waiting so a wake-up retries it.
                var applied = result.Devices.Count == 0 || result.Devices.All(deviceResult =>
                    deviceResult.Status == ProfileDeviceApplyStatus.Applied ||
                    (deviceResult.Status == ProfileDeviceApplyStatus.Skipped &&
                     deviceResult.Items.Count == 0));
                if (!applied && result.Errors.Count == 0)
                {
                    var reasons = result.Devices.SelectMany(item => item.Items)
                        .Select(item => item.Error).Where(error => !string.IsNullOrWhiteSpace(error)).ToArray();
                    var actionable = reasons.Where(reason =>
                        !StringComparer.Ordinal.Equals(reason, RazerHidProfileApplier.ConnectionNotReadyMessage))
                        .ToArray();
                    if (actionable.Length == 0)
                    {
                        // A sleeping wireless device is an expected idle state. The rule
                        // stays pending and retries on wake-up; do not report a failure.
                        waitingForDevice = true;
                    }
                    else
                    {
                        switchErrors.Add(string.Join("; ", actionable));
                        hadFailure = true;
                    }
                }
                _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, applied);
                if (result.Devices.Any(deviceResult =>
                        RazerHidProfileApplier.ShouldRefreshMappings(deviceResult)))
                    _razerHid.InvalidateMappings(change.Device.InstanceId);
            }
            if (nativeChanges.Count > 0)
            {
                await _razerHid.SyncPrivateKeyDriverModeAsync(token).ConfigureAwait(true);
            }

            // The old Studio session handed its devices back to their manual lighting.
            // Reapply only the lighting for rule devices not already handled above.
            if (lightingReady && nextStudioTarget is { IsRule: true } target &&
                (entering || (studioTargetChanged && _lastStudioLightingTarget?.PlaysEffect == true)))
            {
                foreach (var device in nativeDevices.Where(device => nativeChanges.All(change => change.Device != device.Binding)))
                {
                    var error = await ReapplyRuleLightingAsync(device.Descriptor, target.ProfileName, token);
                    if (error is not null)
                    {
                        switchErrors.Add(error);
                        hadFailure = true;
                    }
                }
            }

            if (!ownsLighting && IsRuleLightingActive?.Invoke() == true && SetRuleLighting is { } exit)
            {
                try { await exit(false, null); }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("lighting-rules", $"hand-back failed: {exception.Message}");
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    hadFailure = true;
                    lightingReady = false;
                }
            }

            if (lightingReady && updateStudio && SetStudioLightingTarget is { } applyStudio &&
                (!ownsLighting || IsRuleLightingOverridden?.Invoke() != true))
            {
                try
                {
                    await applyStudio(nextStudioTarget, false);
                    _lastStudioLightingTarget = nextStudioTarget;
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("lighting-rules", $"profile effect apply failed: {exception.Message}");
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    _studioRebindRequested = true;
                    hadFailure = true;
                }
            }
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) ||
            exception is OperationCanceledException && token.IsCancellationRequested)
        {
            switchErrors.Add(RuntimeErrors.Format(exception));
            _profiles.NotifyAutomaticSwitchResult(changes, switchErrors, notifySwitch, waitingForDevice);
            throw;
        }
        _profiles.NotifyAutomaticSwitchResult(changes, switchErrors, notifySwitch, waitingForDevice);

        // The watch loop calls this every second. Rebuilding the rules page for an
        // unchanged document/device set was the per-second UI cost.
        if (changes.Count > 0 || documentChanged || devicesChanged || hadFailure) _rulesChanged();
        return bladeChanged;
    }

    [NotProfileScoped]
    private async Task<string?> ReapplyRuleLightingAsync(
        DeviceDescriptor device, string profileName, CancellationToken token)
    {
        var power = _currentPowerSource();
        if (DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))
            return await _lighting.ApplyLoadedProfileAsync(device, power, token,
                restoreFromStudio: true, bladeOnly: true, profileName: profileName);
        if (_accessories?.OwnsKeyboardRuleDevice(
                new DeviceBindingKey(device.VendorId, device.ProductId, device.Id)) == true)
            return null;
        if (_hidSettingsApplier is null || device.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard))
            return null;
        var selected = DeviceProfileSelection.For(Profile, profileName);
        var result = await _hidSettingsApplier.ApplyLightingOnlyAsync(
            new(selected, device, power, ProfileResolver.Resolve(selected, device, power)) { ForceLighting = true }, token);
        return result.Status == ProfileDeviceApplyStatus.Failed
            ? string.Join("; ", result.Items.Select(item => item.Error).OfType<string>()) : null;
    }

    [NotProfileScoped]
    private async Task<(bool Succeeded, string? Error, bool Changed)> ApplyBladeRuleProfileAsync(
        DeviceDescriptor blade, string profileName, bool forceLighting, RazerDeviceTelemetry? telemetry, CancellationToken token)
    {
        // Live values are display-only. The previous snapshot can predate both the
        // game profile and external changes, so it cannot prove a restore is a no-op.
        try
        {
            telemetry ??= await ReadTelemetryAsync(token, requireFull: true, allowCached: false);
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return (false, RuntimeErrors.Format(exception), false);
        }

        if (telemetry is null || !CanReadTelemetry) return (false, null, false);
        var evidence = PowerSourceResolver.ResolveEvidence(_powerSourceProvider.IsPluggedIn, telemetry.BladeAdapterPower);
        var powerState = evidence.Kind;
        var selected = DeviceProfileSelection.For(Profile, profileName);
        var configuredMode = ProfileResolver.Resolve(selected, blade, powerState).Blade.PerformanceMode;
        if (configuredMode is byte rawMode &&
            Enum.IsDefined(typeof(BladePerformanceMode), rawMode) &&
            BladeModelCapabilities.RequiresAutomaticFanControl(
                blade.ProductId, (BladePerformanceMode)rawMode) &&
            telemetry.BladePerformanceMode is not null &&
            powerState == PowerSourceKind.FullPowerAdapter &&
            PowerSourceResolver.IsVerifiedFullPower(evidence) &&
            (_blade.CoolingPadConnected || _blade.PadlessHyperBoostAccepted))
        {
            var stopError = await _fan.StopAsync("hyperboost-profile", restoreAutomatic: true);
            if (stopError is not null) return (false, stopError, false);
        }
        var result = await _profileApplier.ApplyAsync(
            selected,
            [blade],
            telemetry,
            _deviceTelemetryReader,
            powerState,
            token,
            applyKeyboardBrightness: IsDisplayAvailable,
            coolingPadConnected: _blade.CoolingPadConnected,
            padlessHyperBoostAccepted: _blade.PadlessHyperBoostAccepted,
            adapterPowerVerified: PowerSourceResolver.IsVerifiedFullPower(evidence),
            displayController: _liteMode ? null : _display.Controller,
            applyBladeTuningAsync: _liteMode ? null : _blade.ApplyProfileTuningAsync);
        var lightingError = await _lighting.ApplyLoadedProfileAsync(
            blade, powerState, token,
            restoreFromStudio: forceLighting, document: selected, bladeOnly: true);
        var fan = _liteMode
            ? new BladeFanProfileApplyResult(null, Changed: false)
            : await _fan.ApplyProfileAsync(
                blade, powerState, token, document: selected,
                effectivePerformanceMode:
                    result.EffectiveBladePerformanceMode ?? telemetry.BladePerformanceMode);
        var text = string.Join("; ", result.Errors.Select(DeviceErrorPresenter.FormatBladeModes)
            .Concat(lightingError is null ? Array.Empty<string>() : new[] { lightingError })
            .Concat(fan.Error is null ? Array.Empty<string>() : new[] { fan.Error }));
        return (result.Succeeded && lightingError is null && fan.Error is null,
            text.Length == 0 ? null : text, result.AppliedCount > 0 || fan.Changed);
    }

    /// <summary>
    /// Instance ids whose settings are owned by an active foreground rule.
    /// The ordinary profile pass must not write the base profile over them first.
    /// </summary>
    [NotProfileScoped]
    internal HashSet<string> ResolveRuleTargetInstanceIds()
    {
        var rules = _rulesDocument();
        if (!rules.Enabled) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var executablePath = _activeApplicationProvider.ExecutablePath;

        static string Key(DeviceBindingKey binding) =>
            $"{binding.VendorId:X4}:{binding.ProductId:X4}:{binding.InstanceId.Trim()}";

        var profileNames = Profile.Profiles;
        var rule = DeviceApplicationRuleCatalog.FindForExecutable(rules, executablePath);
        var ruleApplies = rule is not null && profileNames.ContainsKey(rule.ProfileName);
        var activeRuleKeys = _applicationSwitch.States
            .Where(pair => pair.Value.ActiveRuleId is not null &&
                pair.Value.AppliedProfileName is { } applied &&
                profileNames.ContainsKey(applied))
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!ruleApplies && activeRuleKeys.Count == 0) return targets;
        foreach (var device in GetApplicationRuleDevices())
        {
            if (ruleApplies || activeRuleKeys.Contains(Key(device.Binding))) targets.Add(device.Binding.InstanceId);
        }

        return targets;
    }

    [NotProfileScoped]
    internal async Task<bool> ApplyProfileToDeviceAsync(object source, string profileName, CancellationToken token)
    {
        if (!Profile.Profiles.ContainsKey(profileName)) return false;
        if (source is PackMouseViewModel mouse)
            return _packReplay is not null && await _packReplay.ApplyManualAsync(
                mouse, profileName, _applicationSwitch, _deviceOperationGate, token);
        if (_razerHidProfileApplier is null || source is not RazerHidDeviceRowViewModel row) return false;
        var connection = row.Connection;
        await _deviceOperationGate.WaitAsync(token);
        try
        {
            if (connection.IsDisconnected || !ReferenceEquals(connection, row.Connection)) return false;
            var descriptor = connection.ToDescriptor();
            var binding = new DeviceBindingKey(descriptor.VendorId, descriptor.ProductId, connection.InstanceId);
            await CaptureDeviceMappingProfileAsync(binding, profileName, token);
            if (connection.IsDisconnected) return false;
            var selected = DeviceProfileSelection.For(Profile, profileName);
            var result = await _razerHidProfileApplier.ApplyAsync(selected, [descriptor], _currentPowerSource(), token);
            if (connection.IsDisconnected) return false;
            if (result.Devices.Any(RazerHidProfileApplier.ShouldRefreshMappings))
                _razerHid.InvalidateMappings(connection.InstanceId);
            _applicationSwitch.MarkManualOverride(binding);
            return result.Succeeded;
        }
        finally { _deviceOperationGate.Release(); }
    }

    [NotProfileScoped]
    private async Task CaptureDeviceMappingProfileAsync(
        DeviceBindingKey device, string destination, CancellationToken token, bool isAutomatic = false)
    {
        var connection = _razerHid.CurrentConnections.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.InstanceId, device.InstanceId));
        if (connection is null || isAutomatic && connection.Definition.Category == DeviceCategory.Keyboard &&
            _razerHid.KeyboardMappingPolicy.IsStartupOnly(connection.InstanceId)) return;
        var power = _currentPowerSource();
        await _razerHid.CaptureMappingProfileAsync(connection, GetMappingProfileName(connection), token, power,
            device => RazerHidMappingProfileSnapshot.ValidateUnconfirmedSlot(Profile, destination, device, power));
    }

    [NotProfileScoped]
    internal string GetMappingProfileName(RazerHidDeviceConnection connection) =>
        GetDeviceProfileName(new DeviceBindingKey(
            RazerHidDeviceDefinition.VendorId, connection.Definition.ProductId, connection.InstanceId));

    internal string GetDeviceProfileName(DeviceBindingKey device)
    {
        var state = _applicationSwitch.GetState(device);
        return state is { ActiveRuleId: not null, HasManualOverride: false, AppliedProfileName: { } name } && Profile.Profiles.ContainsKey(name)
            ? name : Profile.ActiveProfileName;
    }

    [NotProfileScoped]
    private async Task<ProfileApplyResult?> ApplyLoadedProfileAsync(
        RazerDeviceTelemetry telemetry,
        PowerSourceKind powerState,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? excludedInstanceIds = null)
    {
        var devices = ActiveDescriptors.Where(device => device.ProtocolFamily != DeviceProtocolFamilies.DevicePack &&
            (!_liteMode || !DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)) &&
            excludedInstanceIds?.Contains(device.Id) != true).ToArray();
        var powerEvidence = PowerSourceResolver.ResolveEvidence(
            _powerSourceProvider.IsPluggedIn,
            telemetry.BladeAdapterPower);
        var result = await _profileApplier.ApplyAsync(
            Profile,
            devices,
            telemetry,
            _deviceTelemetryReader,
            powerState,
            cancellationToken,
            applyKeyboardBrightness: IsDisplayAvailable,
            coolingPadConnected: _blade.CoolingPadConnected,
            padlessHyperBoostAccepted: _blade.PadlessHyperBoostAccepted,
            adapterPowerVerified: PowerSourceResolver.IsVerifiedFullPower(powerEvidence),
            displayController: _liteMode ? null : _display.Controller,
            applyBladeTuningAsync: _liteMode ? null : _blade.ApplyProfileTuningAsync);
        if (_packReplay is not null)
            result = await _packReplay.ApplyLoadedAsync(result, powerState, excludedInstanceIds, _applicationSwitch, cancellationToken);
        if (_razerHidProfileApplier is null) return result;

        // USB enumeration omits receiver children and the instance keys used when saving settings.
        var razerHidDevices = _razerHid.CurrentConnections
            .Where(IsRazerHidProfileTarget)
            .Where(connection => excludedInstanceIds?.Contains(connection.InstanceId) != true)
            .Where(connection =>
                !Profile.Profiles.TryGetValue(Profile.ActiveProfileName, out var activeProfile) ||
                !ProfileDeviceBindings.IsExcluded(
                    activeProfile, ProfileResolver.GetDeviceKey(connection.ToDescriptor())))
            .Select(connection => connection.ToDescriptor())
            .ToArray();
        if (razerHidDevices.Length == 0) return result;

        var razerHid = await _razerHidProfileApplier.ApplyAsync(
            Profile, razerHidDevices, powerState, cancellationToken,
            preserveOnboardSelection: true, isAutomatic: !_profiles.IsApplicationPending, mouseDpiReplay: _mouseDpiReplay);
        foreach (var device in razerHidDevices.Where(device => razerHid.Devices.Any(result =>
            result.DeviceId == device.Id && RazerHidProfileApplier.ShouldRefreshMappings(result))))
            _razerHid.InvalidateMappings(device.InstanceId);
        var applied = razerHid.Devices.Sum(device => device.Items.Count(item =>
            item.Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified));
        var unapplied = _profiles.SwitchNotificationPending
            ? razerHid.Devices.Where(device => device.Status == ProfileDeviceApplyStatus.Skipped)
                .SelectMany(device => device.Items).Select(item => item.Error).OfType<string>()
            : [];
        return new ProfileApplyResult(
            result.AppliedCount + applied,
            result.Errors.Concat(razerHid.Errors).Concat(unapplied).ToArray(),
            result.EffectiveBladePerformanceMode);
    }

    [NotProfileScoped]
    private async Task ApplyBleProfileAsync(PowerSourceKind powerState, MouseDpiReplayKind replay,
        CancellationToken cancellationToken, List<string> errors)
    {
        if (_applyBleProfile is null) return;

        try
        {
            await _applyBleProfile(powerState, replay, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("ble", $"profile apply failed: {exception.Message}");
            errors.Add(AppStrings.FormatText("ProfileApplyError", exception.Message));
        }
    }

    [NotProfileScoped]
    private async Task ApplyAccessoryProfilesAsync(
        PowerSourceKind powerState,
        CancellationToken cancellationToken, List<string> errors)
    {
        if (_applyAccessoryProfiles is null)
        {
            return;
        }

        try
        {
            await _applyAccessoryProfiles(powerState, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("profile", $"accessory profile apply failed: {exception.Message}");
            errors.Add(AppStrings.FormatText("ProfileApplyError", exception.Message));
        }
    }
}
