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
    private readonly HashSet<string> _pendingKeyboardReplays = new(StringComparer.OrdinalIgnoreCase);
    private DeviceApplicationRuleDocument? _lastRuleDocument;
    private HashSet<DeviceBindingKey>? _lastRuleDevices;
    private readonly DeviceApplicationRuleLogState _ruleLogState = new();
    private bool _studioRebindRequested;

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
            await ApplyDeviceApplicationRulesCoreAsync(executablePath, token);
            if (_pendingKeyboardReplays.Count > 0 && IsDisplayAvailable && !_profiles.IsApplicationPending &&
                _hidSettingsApplier?.KeyboardBusy() == false)
            {
                var replay = await ApplyLoadedHidAsync(_currentPowerSource(), token, ResolveRuleTargetInstanceIds(), pendingOnly: true);
                if (replay.Errors.Count != 0)
                    _setDeviceOperationError(AppStrings.FormatText("ProfileApplyError", string.Join("; ", replay.Errors)));
            }
        }
        finally { _deviceOperationGate.Release(); }
    }

    [NotProfileScoped]
    private DeviceApplicationSwitchDevice[] GetApplicationRuleDevices()
    {
        var devices = _razerHid.CurrentConnections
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
            .ToArray();
        return devices
            .DistinctBy(device => $"{device.Binding.VendorId:X4}:{device.Binding.ProductId:X4}:{device.Binding.InstanceId}",
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsRazerHidProfileTarget(RazerHidDeviceConnection connection) =>
        connection.Definition.Category is DeviceCategory.Mouse or DeviceCategory.Keyboard ||
        connection.Definition.Category == DeviceCategory.Accessory &&
        connection.Definition.ProductId == LeviathanV2XProtocol.ProductId;

    [NotProfileScoped]
    private async Task ApplyDeviceApplicationRulesCoreAsync(string? executablePath, CancellationToken token, List<string>? errors = null)
    {
        if (!IsDisplayAvailable) return;
        var connections = GetApplicationRuleDevices();
        var foregroundChanged = !StringComparer.OrdinalIgnoreCase.Equals(_lastObservedForegroundExecutablePath, executablePath);
        if (foregroundChanged) ResetRuleLightingOverride?.Invoke();
        var rules = _rulesDocument();
        var documentChanged = !ReferenceEquals(_lastRuleDocument, rules);
        var deviceSet = connections.Select(connection => connection.Binding).ToHashSet();
        var devicesChanged = _lastRuleDevices is null || !_lastRuleDevices.SetEquals(deviceSet);
        var manualChange = Interlocked.Exchange(ref _applicationSwitchRequested, 0) == 2;
        var changes = _applicationSwitch.Update(rules, connections, Profile, executablePath,
            foregroundChanged: foregroundChanged,
            manualChange: manualChange);
        // A missing outgoing layer would enter driver mode before the applier even sees the rule.
        // Keep such rules pending without repeating Studio takeover and private-key sync every tick.
        bool KeyboardBusy(DeviceDescriptor device) => device.Category == DeviceCategory.Keyboard &&
            _razerHid.ResolveConnection(device) is { } connection && _hidSettingsApplier?.DeferKeyboard(connection) == true;
        bool HasMappings(DeviceDescriptor device, string name) => RazerHidProfileApplier.HasMappingSettings(
            ProfileResolver.Resolve(Profile, device, _currentPowerSource(), name).Keyboard);
        var waitingForDevice = false;
        if (changes.Count > 0)
        {
            var ready = changes.Where(change =>
            {
                var device = connections.Single(item => item.Binding.Equals(change.Device)).Descriptor;
                return !KeyboardBusy(device) || ProfileDeviceBindings.IsExcluded(Profile.Profiles[change.ProfileName], change.Device) ||
                    !HasMappings(device, change.ProfileName);
            }).ToArray();
            waitingForDevice = ready.Length != changes.Count;
            changes = ready;
        }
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
            if (ownsLighting && (entering || changes.Count > 0 || studioTargetChanged) && SetRuleLighting is { } enter)
            {
                var lightingTargets = entering || studioTargetChanged
                    ? connections.Select(device => device.Binding.InstanceId).ToArray()
                    : changes.Select(change => change.Device.InstanceId).ToArray();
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
                if (Profile.Profiles.TryGetValue(change.ProfileName, out var changedDefinition) &&
                    ProfileDeviceBindings.IsExcluded(changedDefinition, change.Device))
                {
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, succeeded: true);
                    continue;
                }
                var forceLighting = IsRuleLightingActive?.Invoke() == true &&
                    (change.RuleId is null || ownsLighting);
                var device = connections.Single(item => item.Binding.Equals(change.Device));
                if (_accessories is not null && (device.Descriptor.Category == DeviceCategory.Headset ||
                    device.Descriptor.Category == DeviceCategory.Keyboard && _accessories.OwnsKeyboardRuleDevice(change.Device)))
                {
                    var accessoryProfile = DeviceProfileSelection.For(Profile, change.ProfileName);
                    var succeeded = false;
                    try
                    {
                        var accessory = device.Descriptor.Category == DeviceCategory.Headset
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
                    var (succeeded, error) = await ApplyBladeRuleProfileAsync(
                        device.Descriptor, change.ProfileName, forceLighting, token);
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
                try
                {
                    if (device.Descriptor.Category != DeviceCategory.Keyboard || HasMappings(device.Descriptor, change.ProfileName) ||
                        !KeyboardBusy(device.Descriptor))
                        await CaptureDeviceMappingProfileAsync(change.Device, token, isAutomatic: true);
                }
                catch (RazerHidProfileApplier.KeyboardReplayDeferredException)
                {
                    waitingForDevice = true;
                    continue;
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    switchErrors.Add(RuntimeErrors.Format(exception));
                    hadFailure = true;
                    _applicationSwitch.Complete(change.Device, change.ProfileName, change.RuleId, false);
                    continue;
                }
                _pendingKeyboardReplays.Remove(change.Device.InstanceId);
                var selected = DeviceProfileSelection.For(Profile, change.ProfileName);
                var result = await _razerHidProfileApplier.ApplyAsync(
                    selected, [device.Descriptor], _currentPowerSource(), token,
                    forceLighting: forceLighting, isAutomatic: true);
                switchErrors.AddRange(result.Errors);
                if (!result.Succeeded) hadFailure = true;
                if (result.Devices.Any(d => d.Items.Contains(RazerHidProfileApplier.KeyboardDeferred)))
                {
                    waitingForDevice = true;
                    continue;
                }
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
            if (changes.Count > 0)
            {
                await _razerHid.SyncPrivateKeyDriverModeAsync(token).ConfigureAwait(true);
            }

            // The old Studio session handed its devices back to their manual lighting.
            // Reapply only the lighting for rule devices not already handled above.
            if (lightingReady && nextStudioTarget is { IsRule: true } target &&
                (entering || (studioTargetChanged && _lastStudioLightingTarget?.PlaysEffect == true)))
            {
                foreach (var device in connections.Where(device => changes.All(change => change.Device != device.Binding)))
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
        if (changes.Count > 0 || documentChanged || devicesChanged || hadFailure)
        {
            _rulesChanged();
        }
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
    private async Task<(bool Succeeded, string? Error)> ApplyBladeRuleProfileAsync(
        DeviceDescriptor blade,
        string profileName,
        bool forceLighting,
        CancellationToken token)
    {
        var powerState = _currentPowerSource();
        RazerDeviceTelemetry telemetry;
        try
        {
            telemetry = _lastTelemetry ??
                await _deviceTelemetryReader.ReadAsync(PeripheralDescriptors, token);
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return (false, RuntimeErrors.Format(exception));
        }

        _lastTelemetry = telemetry;
        var evidence = PowerSourceResolver.ResolveEvidence(
            _powerSourceProvider.IsPluggedIn,
            telemetry.BladeAdapterPower);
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
            if (stopError is not null) return (false, stopError);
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
            text.Length == 0 ? null : text);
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
        foreach (var device in GetApplicationRuleDevices())
        {
            if (ruleApplies || activeRuleKeys.Contains(Key(device.Binding)))
            {
                targets.Add(device.Binding.InstanceId);
            }
        }

        return targets;
    }

    [NotProfileScoped]
    internal async Task<bool> ApplyProfileToDeviceAsync(object source, string profileName, CancellationToken token)
    {
        if (_razerHidProfileApplier is null || source is not RazerHidDeviceRowViewModel row ||
            !Profile.Profiles.ContainsKey(profileName)) return false;
        await _deviceOperationGate.WaitAsync(token);
        try
        {
            var descriptor = row.Connection.ToDescriptor();
            await CaptureDeviceMappingProfileAsync(new DeviceBindingKey(
                descriptor.VendorId, descriptor.ProductId, row.Connection.InstanceId), token);
            var selected = DeviceProfileSelection.For(Profile, profileName);
            var result = await _razerHidProfileApplier.ApplyAsync(selected, [descriptor], _currentPowerSource(), token);
            _pendingKeyboardReplays.Remove(row.Connection.InstanceId);
            if (result.Devices.Any(deviceResult =>
                    RazerHidProfileApplier.ShouldRefreshMappings(deviceResult)))
                _razerHid.InvalidateMappings(row.Connection.InstanceId);
            _applicationSwitch.MarkManualOverride(new DeviceBindingKey(descriptor.VendorId, descriptor.ProductId, row.Connection.InstanceId));
            return result.Succeeded;
        }
        finally { _deviceOperationGate.Release(); }
    }

    [NotProfileScoped]
    private async Task CaptureDeviceMappingProfileAsync(
        DeviceBindingKey device, CancellationToken token, bool isAutomatic = false)
    {
        var connection = _razerHid.CurrentConnections.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.InstanceId, device.InstanceId));
        if (connection is not null && !(isAutomatic && connection.Definition.Category == DeviceCategory.Keyboard &&
            _razerHid.KeyboardMappingPolicy.IsStartupOnly(connection.InstanceId)))
            await _razerHid.CaptureMappingProfileAsync(connection, GetMappingProfileName(connection), token,
                beforeSwitch: isAutomatic ? () => _hidSettingsApplier?.CheckKeyboardInput(connection) : null);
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
        var devices = ActiveDescriptors.Where(device => !_liteMode || !DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))
            .Where(device => excludedInstanceIds?.Contains(device.Id) != true).ToArray();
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
        var razerHid = await ApplyLoadedHidAsync(powerState, cancellationToken, excludedInstanceIds);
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
    private async Task<DeviceProfileApplySummary> ApplyLoadedHidAsync(PowerSourceKind power, CancellationToken token,
        IReadOnlySet<string>? excludedInstanceIds, bool pendingOnly = false)
    {
        if (_razerHidProfileApplier is null) return new([], []);
        // Keep only instance ids while waiting. Re-resolve devices, profile and exclusions after input stops.
        var devices = _razerHid.CurrentConnections.Where(IsRazerHidProfileTarget)
            .Where(c => (!pendingOnly || _pendingKeyboardReplays.Contains(c.InstanceId)) &&
                excludedInstanceIds?.Contains(c.InstanceId) != true)
            .Select(c => c.ToDescriptor()).ToArray();
        var summary = await _razerHidProfileApplier.ApplyAsync(Profile, devices, power, token,
            preserveOnboardSelection: true, isAutomatic: !_profiles.IsApplicationPending);
        _pendingKeyboardReplays.Clear();
        foreach (var result in summary.Devices)
        {
            var instanceId = devices.First(d => d.Id == result.DeviceId).InstanceId!;
            if (result.Items.Contains(RazerHidProfileApplier.KeyboardDeferred)) _pendingKeyboardReplays.Add(instanceId);
            if (RazerHidProfileApplier.ShouldRefreshMappings(result)) _razerHid.InvalidateMappings(instanceId);
        }
        return summary;
    }

    [NotProfileScoped]
    private async Task ApplyBleProfileAsync(PowerSourceKind powerState, CancellationToken cancellationToken, List<string> errors)
    {
        if (_applyBleProfile is null) return;

        try
        {
            await _applyBleProfile(powerState, cancellationToken);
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
        if (_applyAccessoryProfiles is null) return;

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
